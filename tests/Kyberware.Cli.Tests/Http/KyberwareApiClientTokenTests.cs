using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

/// <summary>How <see cref="KyberwareApiClient"/> sends the tokens of a token session and renews them after a 401.</summary>
public sealed class KyberwareApiClientTokenTests
{
    private const string Key = "0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f";

    private const string TenantJson = """
        {"id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","slug":"acme","name":"Acme Corp","status":"active","consent_mode":"aggregate_only","created_at":"2026-11-30T10:00:00+00:00"}
        """;

    private static readonly Uri Server = new("https://kyberware.test");

    private static readonly CreateTenantRequest Body = new() { Slug = "acme", Name = "Acme Corp", ConsentMode = "aggregate_only" };

    private readonly FakeTokenSource _tokens = new();
    private readonly List<TimeSpan> _delays = [];
    private readonly List<string> _notices = [];
    private readonly List<string> _log = [];
    private readonly List<HttpRequestMessage> _messages = [];
    private readonly List<string> _bearers = [];

    [Fact]
    public async Task Every_attempt_asks_the_source_for_the_token_it_sends()
    {
        using FakeHttpMessageHandler handler = Script(
            () =>
            {
                // A renewal by another command between two attempts: the next attempt sends the new token.
                _tokens.Current = FakeTokenSource.RenewedAccessToken;
                return Status(HttpStatusCode.ServiceUnavailable);
            },
            Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, _tokens.GetCalls);
        Assert.Equal(0, _tokens.RenewCalls);
        Assert.Equal(new[] { "Bearer " + FakeTokenSource.AccessToken, "Bearer " + FakeTokenSource.RenewedAccessToken }, _bearers);
        Assert.All(handler.Requests, request => Assert.False(request.Headers.ContainsKey("X-Api-Key")));
    }

    [Fact]
    public async Task A_401_is_answered_once_with_a_renewed_token_and_the_same_key_and_body()
    {
        using FakeHttpMessageHandler handler = Script(Unauthorized, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(2, _messages.Distinct().Count());
        Assert.Equal(new[] { "Bearer " + FakeTokenSource.AccessToken, "Bearer " + FakeTokenSource.RenewedAccessToken }, _bearers);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
        Assert.All(handler.Requests, request => Assert.Equal(handler.Requests[0].Body, request.Body));
        Assert.Equal(1, _tokens.GetCalls);
        Assert.Equal(1, _tokens.RenewCalls);
        Assert.Equal(new[] { FakeTokenSource.AccessToken }, _tokens.Rejected);
        Assert.Empty(_delays);
        Assert.Contains(KyberwareApiClient.RenewedTokenLine, _log);
        Assert.Equal("Renewed the sign-in token after HTTP 401.", KyberwareApiClient.RenewedTokenLine);
        AssertNoToken(_log.Concat(_notices));
    }

    [Fact]
    public async Task A_second_401_stands()
    {
        using FakeHttpMessageHandler handler = Script(Unauthorized);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(() => PostAsync(client));

        Assert.Equal(401, failure.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(1, _tokens.RenewCalls);
        AssertNoToken([failure.ToString()]);
    }

    [Fact]
    public async Task An_expired_token_at_an_older_server_is_renewed_before_the_server_is_named()
    {
        // Without the renewal first, an expired token would look like a server that is too old.
        using FakeHttpMessageHandler handler = Script(UnauthorizedByOlderServer, Created);
        handler.NamesItsApi = false;
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(1, _tokens.RenewCalls);

        CliException tooOld = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.True(tooOld.IsServerTooOld);
    }

    [Fact]
    public async Task Without_a_renewed_token_the_401_stands()
    {
        _tokens.RenewTo = null;
        using FakeHttpMessageHandler handler = Script(Unauthorized, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(401, failure.StatusCode);
        Assert.Single(handler.Requests);
        Assert.Equal(1, _tokens.RenewCalls);
        Assert.DoesNotContain(KyberwareApiClient.RenewedTokenLine, _log);
    }

    [Fact]
    public async Task A_raw_get_is_sent_again_as_a_new_message_with_the_renewed_token()
    {
        HttpRequestOptionsKey<string> optionKey = new("kyberware.test");
        List<string> options = [];
        List<string> accepts = [];
        List<string> extras = [];
        int next = 0;
        using FakeHttpMessageHandler handler = new((request, _) =>
        {
            _messages.Add(request);
            _bearers.Add(request.Headers.Authorization?.ToString() ?? "none");
            accepts.Add(request.Headers.Accept.ToString());
            extras.Add(request.Headers.TryGetValues("X-Kyberware-Test", out IEnumerable<string>? values) ? string.Join(",", values) : "none");
            options.Add(request.Options.TryGetValue(optionKey, out string? option) ? option : "none");
            return Task.FromResult(next++ == 0 ? Unauthorized() : Text(HttpStatusCode.OK, "event: snapshot\ndata: {}\n\n", "text/event-stream"));
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/v1/analytics/stream?from=2026-12-01T11:59:00Z", UriKind.Relative));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("X-Kyberware-Test", "kept");
        request.Options.Set(optionKey, "kept");
        request.Version = HttpVersion.Version20;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

        using HttpResponseMessage response = await client.SendRawAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, _messages.Count);
        Assert.NotSame(_messages[0], _messages[1]);
        Assert.Same(request, _messages[0]);
        Assert.Equal(new[] { "Bearer " + FakeTokenSource.AccessToken, "Bearer " + FakeTokenSource.RenewedAccessToken }, _bearers);
        Assert.Equal(new[] { "text/event-stream", "text/event-stream" }, accepts);
        Assert.Equal(new[] { "kept", "kept" }, extras);
        Assert.Equal(new[] { "kept", "kept" }, options);
        Assert.Equal(_messages[0].RequestUri, _messages[1].RequestUri);
        Assert.Equal(HttpMethod.Get, _messages[1].Method);
        Assert.Equal(HttpVersion.Version20, _messages[1].Version);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, _messages[1].VersionPolicy);
        Assert.Equal(1, _tokens.GetCalls);
        Assert.Equal(1, _tokens.RenewCalls);
        Assert.Contains(KyberwareApiClient.RenewedTokenLine, _log);
    }

    [Fact]
    public async Task A_raw_request_with_content_is_not_sent_again()
    {
        using FakeHttpMessageHandler handler = Script(Unauthorized, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/import", UriKind.Relative))
        {
            Content = new StringContent("{\"slug\":\"autumn\"}\n", Encoding.UTF8, "application/x-ndjson"),
        };

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.SendRawAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(401, failure.StatusCode);
        Assert.Single(handler.Requests);
        Assert.Equal(0, _tokens.RenewCalls);
    }

    [Fact]
    public void A_client_takes_either_a_credential_or_a_token_source()
    {
        using HttpClient http = new();

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new KyberwareApiClient(http, Server, "kyberware_Ab12Cd34_S3cretS3cretS3cretS3cretS3cretS3cretS3cretAb", tokens: _tokens));

        Assert.Equal("tokens", ex.ParamName);
        Assert.DoesNotContain("S3cret", ex.Message, StringComparison.Ordinal);
        _ = new KyberwareApiClient(http, Server, credential: null, tokens: _tokens);
        _ = new KyberwareApiClient(http, Server, credential: "  ", tokens: _tokens);
    }

    [Fact]
    public async Task A_failure_of_the_source_before_the_first_request_is_marked_as_nothing_sent()
    {
        CliException signedOut = new("You are not signed in: there is no stored sign-in.", ExitCodes.Unauthorized, "Sign in with `kyberware login`.");
        _tokens.GetFailure = signedOut;
        using FakeHttpMessageHandler handler = Script(Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Same(signedOut, failure);
        Assert.True(failure.RequestNotSent);
        Assert.Empty(handler.Requests);
        Assert.Equal(1, _tokens.GetCalls);
        Assert.Equal(ExitCodes.Unauthorized, failure.ExitCode);
    }

    [Fact]
    public async Task A_failure_of_the_source_on_a_raw_request_is_marked_as_nothing_sent()
    {
        CliException unreachable = new("Cannot reach the identity provider.", ExitCodes.ServerError, "Try again.");
        _tokens.GetFailure = unreachable;
        using FakeHttpMessageHandler handler = Script(Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/v1/exports/tenant", UriKind.Relative));

        CliException failure = await Assert.ThrowsAsync<CliException>(() => client.SendRawAsync(request, TestContext.Current.CancellationToken));

        Assert.Same(unreachable, failure);
        Assert.True(failure.RequestNotSent);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_failed_renewal_after_a_401_is_marked_as_nothing_processed()
    {
        CliException ended = new("The identity provider ended the sign-in of profile default.", ExitCodes.Unauthorized, "Sign in again with `kyberware login`.");
        _tokens.RenewFailure = ended;
        using FakeHttpMessageHandler handler = Script(Unauthorized, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Same(ended, failure);
        Assert.True(failure.RequestNotSent);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_failure_of_the_source_after_rate_limits_only_is_marked_as_nothing_processed()
    {
        CliException ended = new("The sign-in of profile default ended.", ExitCodes.Unauthorized, "Sign in again with `kyberware login`.");
        using FakeHttpMessageHandler handler = Script(() =>
        {
            _tokens.GetFailure = ended;
            return Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited);
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Same(ended, failure);
        Assert.True(failure.RequestNotSent);
        Assert.Single(handler.Requests);
        Assert.Equal(2, _tokens.GetCalls);
    }

    [Fact]
    public async Task A_failure_of_the_source_after_an_attempt_that_may_have_been_processed_is_not_marked()
    {
        CliException ended = new("The sign-in of profile default ended.", ExitCodes.Unauthorized, "Sign in again with `kyberware login`.");
        using FakeHttpMessageHandler handler = Script(() =>
        {
            _tokens.GetFailure = ended;
            return Status(HttpStatusCode.ServiceUnavailable);
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Same(ended, failure);
        Assert.False(failure.RequestNotSent);
        Assert.Single(handler.Requests);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, _delays);
    }

    [Fact]
    public async Task A_failure_of_the_source_after_a_missing_answer_is_not_marked()
    {
        CliException ended = new("The sign-in of profile default ended.", ExitCodes.Unauthorized, "Sign in again with `kyberware login`.");
        using FakeHttpMessageHandler handler = Script(() =>
        {
            _tokens.GetFailure = ended;
            throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection reset.");
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Same(ended, failure);
        Assert.False(failure.RequestNotSent);
    }

    [Fact]
    public async Task A_failure_of_the_source_is_not_retried_and_not_worded_as_a_network_failure()
    {
        CliException unreachable = new("Cannot reach the identity provider at https://id.example.com.", ExitCodes.ServerError, "Try again.");
        _tokens.GetFailure = unreachable;
        using FakeHttpMessageHandler handler = Script(Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken, retryOnRateLimit: true));

        Assert.Same(unreachable, failure);
        Assert.Equal(1, _tokens.GetCalls);
        Assert.Empty(_delays);
        Assert.DoesNotContain("Cannot reach the Kyberware server", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_cannot_be_sent_in_a_header_is_refused_before_any_request()
    {
        _tokens.Current = "not a\ttoken";
        using FakeHttpMessageHandler handler = Script(Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException failure = await Assert.ThrowsAsync<CliException>(() => PostAsync(client));

        Assert.Equal(ExitCodes.Unauthorized, failure.ExitCode);
        Assert.True(failure.RequestNotSent);
        Assert.Empty(handler.Requests);
        Assert.DoesNotContain("not a", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_call_of_the_source_gets_the_clients_own_callbacks()
    {
        Action<string> verbose = _log.Add;
        Action<string> notice = _notices.Add;
        _tokens.RenewalNotice = "The renewed sign-in of profile default could not be stored, so the next command may ask you to sign in again.";
        using FakeHttpMessageHandler handler = Script(Unauthorized, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, null, verbose, (_, _) => Task.CompletedTask, notice, _tokens);

        _ = await PostAsync(client);

        Assert.Equal(2, _tokens.Logs.Count);
        Assert.All(_tokens.Logs, log =>
        {
            Assert.Same(verbose, log.Verbose);
            Assert.Same(notice, log.Notice);
        });
        Assert.Equal(
            new[] { "The renewed sign-in of profile default could not be stored, so the next command may ask you to sign in again." },
            _notices);
    }

    [Fact]
    public async Task Without_a_verbose_log_the_source_gets_none()
    {
        using FakeHttpMessageHandler handler = Script(Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, null, verboseLog: null, notice: _notices.Add, tokens: _tokens);

        _ = await PostAsync(client);

        TokenSourceLog log = Assert.Single(_tokens.Logs);
        Assert.Null(log.Verbose);
        Assert.NotNull(log.Notice);
    }

    private KyberwareApiClient CreateClient(HttpClient http) =>
        new(
            http,
            Server,
            credential: null,
            _log.Add,
            (wait, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _delays.Add(wait);
                return Task.CompletedTask;
            },
            _notices.Add,
            _tokens);

    private static Task<TenantResponse> PostAsync(KyberwareApiClient client) =>
        client.SendAsync<CreateTenantRequest, TenantResponse>(
            HttpMethod.Post, "/api/v1/tenants", Body, Key, TestContext.Current.CancellationToken);

    /// <summary>A handler that plays the answers in order, the last one repeating, and records every message and its bearer.</summary>
    private FakeHttpMessageHandler Script(params Func<HttpResponseMessage>[] answers)
    {
        int next = 0;
        return new FakeHttpMessageHandler((request, _) =>
        {
            _messages.Add(request);
            _bearers.Add(request.Headers.Authorization?.ToString() ?? "none");
            Func<HttpResponseMessage> answer = answers[Math.Min(next, answers.Length - 1)];
            next++;
            return Task.FromResult(answer());
        });
    }

    /// <summary>Fails, without printing a token, when any text carries one of the fake tokens.</summary>
    private static void AssertNoToken(IEnumerable<string> texts)
    {
        bool leaked = texts.Any(text => text.Contains(FakeTokenSource.AccessToken, StringComparison.Ordinal)
            || text.Contains(FakeTokenSource.RenewedAccessToken, StringComparison.Ordinal));
        Assert.False(leaked, "A sign-in token shows up in a text.");
    }

    private static HttpResponseMessage Created() => Text(HttpStatusCode.Created, TenantJson, "application/json");

    private static HttpResponseMessage Unauthorized() =>
        Text(
            HttpStatusCode.Unauthorized,
            """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401}""",
            "application/problem+json");

    private static HttpResponseMessage UnauthorizedByOlderServer() =>
        Text(
            HttpStatusCode.Unauthorized,
            """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"trace_id":"0HN8:1"}""",
            "application/problem+json");

    private static HttpResponseMessage Status(HttpStatusCode status) =>
        Text(
            status,
            "{\"status\":" + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}",
            "application/problem+json");

    private static HttpResponseMessage Problem(HttpStatusCode status, string type) =>
        Text(
            status,
            "{\"type\":\"" + type + "\",\"status\":" + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}",
            "application/problem+json");

    private static HttpResponseMessage Text(HttpStatusCode status, string body, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
}
