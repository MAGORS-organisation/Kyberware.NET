using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

public sealed class KyberwareApiClientRetryTests
{
    private const string Credential = "kyberware_Ab12Cd34_S3cretS3cretS3cretS3cretS3cretS3cretS3cretAb";

    private const string Key = "0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f";

    private const string TenantJson = """
        {"id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","slug":"acme","name":"Acme Corp","status":"active","consent_mode":"aggregate_only","created_at":"2026-11-30T10:00:00+00:00"}
        """;

    private static readonly Uri Server = new("https://kyberware.test");

    private static readonly CreateTenantRequest Body = new() { Slug = "acme", Name = "Acme Corp", ConsentMode = "aggregate_only" };

    private readonly List<TimeSpan> _delays = [];
    private readonly List<string> _notices = [];
    private readonly List<string> _log = [];
    private readonly List<HttpRequestMessage> _messages = [];

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_keyed_write_is_retried_after_a_gateway_failure_with_the_same_key_and_body_in_a_new_request(HttpStatusCode status)
    {
        using FakeHttpMessageHandler handler = Script(() => Status(status), () => Status(status), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client, Key);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
        Assert.All(handler.Requests, request => Assert.Equal(handler.Requests[0].Body, request.Body));
        Assert.All(handler.Requests, request => Assert.Equal("application/json; charset=utf-8", request.ContentType));
        Assert.Equal("""{"slug":"acme","name":"Acme Corp","consent_mode":"aggregate_only"}""", handler.Requests[0].Body);
        Assert.Equal(3, _messages.Distinct().Count());
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3) }, _delays);
        Assert.Empty(_notices);
        Assert.Contains("Retrying POST /api/v1/tenants in 1 s (attempt 2 of 3).", _log);
        Assert.Contains("Retrying POST /api/v1/tenants in 3 s (attempt 3 of 3).", _log);
        AssertNoSecret(string.Join('\n', _log));
    }

    [Fact]
    public async Task A_rate_limit_waits_the_retry_after_and_announces_a_long_wait()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited, retryAfter: TimeSpan.FromSeconds(12)),
            Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await PostAsync(client, Key);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(12) }, _delays);
        Assert.Equal(new[] { "Waiting 12 seconds before trying again (the server's rate limit was reached)." }, _notices);
        Assert.Contains("Retrying POST /api/v1/tenants in 12 s (attempt 2 of 3).", _log);
    }

    [Fact]
    public async Task A_rate_limit_without_retry_after_waits_five_seconds()
    {
        using FakeHttpMessageHandler handler = Script(() => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await PostAsync(client, Key);

        Assert.Equal(new[] { TimeSpan.FromSeconds(5) }, _delays);
        Assert.Equal(new[] { "Waiting 5 seconds before trying again (the server's rate limit was reached)." }, _notices);
    }

    [Fact]
    public async Task An_earlier_attempt_in_progress_is_waited_for_with_the_same_key()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Problem(HttpStatusCode.Conflict, ProblemCodes.IdempotencyConflict, reason: "in_progress"),
            Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await PostAsync(client, Key);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, _delays);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task A_missing_answer_is_retried_and_only_the_last_one_is_reported()
    {
        using FakeHttpMessageHandler handler = Script(Refused, Refused, Refused);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException error = await Assert.ThrowsAsync<CliException>(() => PostAsync(client, Key));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot reach the Kyberware server at https://kyberware.test: the connection was refused.", error.Message);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3) }, _delays);
        Assert.Equal(3, _log.Count(line => line.StartsWith("POST /api/v1/tenants → failed: the connection was refused", StringComparison.Ordinal)));
        AssertNoSecret(error.ToString());
    }

    [Fact]
    public async Task A_missing_answer_then_an_answer_succeeds()
    {
        using FakeHttpMessageHandler handler = Script(Refused, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client, Key);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, _delays);
    }

    [Fact]
    public async Task A_timeout_is_retried_like_a_missing_answer()
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(async (_, cancellationToken) =>
        {
            calls++;
            if (calls == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return Created();
        });
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromMilliseconds(200) };
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client, Key);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, calls);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, _delays);
        Assert.Contains(_log, line => line.StartsWith("POST /api/v1/tenants → timed out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_gateway_failure_stops_after_three_attempts_with_the_last_answer()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.ServiceUnavailable));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(() => PostAsync(client, Key));

        Assert.Equal(503, failure.StatusCode);
        Assert.Equal(WriteRetryPolicy.MaxAttempts, handler.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3) }, _delays);
    }

    public static TheoryData<string> NotRetried => ["500", "400", "404", "different_request", "long_retry_after", "429_long_retry_after"];

    [Theory]
    [MemberData(nameof(NotRetried))]
    public async Task Failures_that_are_not_worth_another_attempt_are_sent_once(string kind)
    {
        Func<HttpResponseMessage> answer = kind switch
        {
            "500" => () => Status(HttpStatusCode.InternalServerError),
            "400" => () => Problem(HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed),
            "404" => () => Problem(HttpStatusCode.NotFound, "https://kyberware.net/problems/not-found"),
            "different_request" => () => Problem(HttpStatusCode.Conflict, ProblemCodes.IdempotencyConflict, reason: "different_request"),
            "long_retry_after" => () => Problem(HttpStatusCode.ServiceUnavailable, ProblemCodes.DependencyUnavailable, retryAfter: TimeSpan.FromSeconds(60)),
            _ => () => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited, retryAfter: TimeSpan.FromSeconds(31)),
        };
        using FakeHttpMessageHandler handler = Script(answer, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<KyberwareApiException>(() => PostAsync(client, Key));

        Assert.Single(handler.Requests);
        Assert.Empty(_delays);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task A_write_without_a_key_is_sent_once()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.ServiceUnavailable), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<KyberwareApiException>(() => PostAsync(client, idempotencyKey: null));

        Assert.Single(handler.Requests);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task A_get_is_never_retried_by_default()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.ServiceUnavailable), Ok);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Single(handler.Requests);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task A_get_is_not_retried_after_a_rate_limit_unless_asked()
    {
        using FakeHttpMessageHandler handler = Script(() => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited), Ok);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(429, failure.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_get_asked_to_waits_out_a_rate_limit_and_requests_the_same_address_again()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited, retryAfter: TimeSpan.FromSeconds(2)),
            Ok);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);
        Dictionary<string, string?> query = new() { ["cursor"] = "abc" };

        TenantResponse tenant = await client.GetAsync<TenantResponse>(
            "/api/v1/tenants/me", query, TestContext.Current.CancellationToken, retryOnRateLimit: true);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("https://kyberware.test/api/v1/tenants/me?cursor=abc", request.Uri.AbsoluteUri));
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, _delays);
        Assert.Contains("Retrying GET /api/v1/tenants/me in 2 s (attempt 2 of 3).", _log);
    }

    [Fact]
    public async Task A_get_asked_to_still_stops_after_three_rate_limits_and_retries_nothing_else()
    {
        using FakeHttpMessageHandler limited = Script(() => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited));
        using HttpClient http = new(limited);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<KyberwareApiException>(() => client.GetAsync<TenantResponse>(
            "/api/v1/tenants/me", null, TestContext.Current.CancellationToken, retryOnRateLimit: true));

        Assert.Equal(3, limited.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5) }, _delays);

        using FakeHttpMessageHandler unavailable = Script(() => Status(HttpStatusCode.ServiceUnavailable), Ok);
        using HttpClient other = new(unavailable);
        KyberwareApiClient second = new(other, Server, Credential, delay: (_, _) => Task.CompletedTask);

        await Assert.ThrowsAsync<KyberwareApiException>(() => second.GetAsync<TenantResponse>(
            "/api/v1/tenants/me", null, TestContext.Current.CancellationToken, retryOnRateLimit: true));

        Assert.Single(unavailable.Requests);
    }

    [Fact]
    public async Task The_bodiless_send_reads_the_json_answer_and_retries_with_the_same_key()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.BadGateway), Ok);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await client.SendAsync<TenantResponse>(
            HttpMethod.Post, "/api/v1/links/7319422148110589953/archive", Key, TestContext.Current.CancellationToken);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Null(request.Body);
            Assert.Equal(Key, request.Headers["Idempotency-Key"]);
            Assert.Equal("Bearer " + Credential, request.Headers["Authorization"]);
        });
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, _delays);
    }

    [Fact]
    public async Task The_send_without_an_answer_body_retries_with_the_same_key()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Status(HttpStatusCode.ServiceUnavailable),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await client.SendAsync(HttpMethod.Delete, "/api/v1/links/7319422148110589953", Key, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
    }

    [Fact]
    public async Task A_redirect_is_never_retried()
    {
        using FakeHttpMessageHandler handler = Script(() => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException error = await Assert.ThrowsAsync<CliException>(() => PostAsync(client, Key));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(1, null, false, true, 1.0)]
    [InlineData(2, null, false, true, 3.0)]
    [InlineData(3, null, false, true, null)]
    [InlineData(1, 503, false, false, 1.0)]
    [InlineData(2, 502, false, false, 3.0)]
    [InlineData(1, 504, true, false, 7.0)]
    [InlineData(1, 429, false, false, 5.0)]
    [InlineData(1, 429, true, false, 7.0)]
    [InlineData(1, 500, false, false, null)]
    [InlineData(1, 409, false, false, null)]
    [InlineData(1, 401, false, false, null)]
    public void The_policy_decides_the_wait(int attempt, int? status, bool withRetryAfter, bool noResponse, double? expectedSeconds)
    {
        TimeSpan? wait = WriteRetryPolicy.NextDelay(
            attempt,
            status is int code ? (HttpStatusCode)code : null,
            problem: null,
            withRetryAfter ? TimeSpan.FromSeconds(7) : null,
            noResponse);

        Assert.Equal(expectedSeconds is double seconds ? TimeSpan.FromSeconds(seconds) : null, wait);
    }

    [Fact]
    public void The_policy_retries_only_the_in_progress_conflict()
    {
        ApiProblem inProgress = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/idempotency-conflict","status":409,"reason":"in_progress"}""")!;
        ApiProblem different = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/idempotency-conflict","status":409,"reason":"different_request"}""")!;
        ApiProblem writeConflict = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/write-conflict","status":409}""")!;

        Assert.Equal(TimeSpan.FromSeconds(2), WriteRetryPolicy.NextDelay(1, HttpStatusCode.Conflict, inProgress, null, false));
        Assert.Null(WriteRetryPolicy.NextDelay(1, HttpStatusCode.Conflict, different, null, false));
        Assert.Null(WriteRetryPolicy.NextDelay(1, HttpStatusCode.Conflict, writeConflict, null, false));
        Assert.Null(WriteRetryPolicy.NextDelay(1, HttpStatusCode.ServiceUnavailable, null, TimeSpan.FromSeconds(31), false));
        Assert.Equal(TimeSpan.FromSeconds(30), WriteRetryPolicy.NextDelay(1, HttpStatusCode.ServiceUnavailable, null, TimeSpan.FromSeconds(30), false));
    }

    [Theory]
    [InlineData(1, 429, false, false, 5.0)]
    [InlineData(2, 429, false, false, 5.0)]
    [InlineData(1, 429, true, false, 7.0)]
    [InlineData(3, 429, false, false, null)]
    [InlineData(1, null, false, true, null)]
    [InlineData(1, 502, false, false, null)]
    [InlineData(1, 503, false, false, null)]
    [InlineData(1, 504, false, false, null)]
    [InlineData(1, 503, true, false, null)]
    [InlineData(1, 500, false, false, null)]
    public void A_write_that_is_not_repeat_safe_is_sent_again_only_after_a_rate_limit(
        int attempt,
        int? status,
        bool withRetryAfter,
        bool noResponse,
        double? expectedSeconds)
    {
        TimeSpan? wait = WriteRetryPolicy.NextDelay(
            attempt,
            status is int code ? (HttpStatusCode)code : null,
            problem: null,
            withRetryAfter ? TimeSpan.FromSeconds(7) : null,
            noResponse,
            WriteReplay.NotProcessedOnly);

        Assert.Equal(expectedSeconds is double seconds ? TimeSpan.FromSeconds(seconds) : null, wait);
    }

    [Fact]
    public void A_write_that_is_not_repeat_safe_neither_waits_out_a_long_rate_limit_nor_an_earlier_attempt()
    {
        ApiProblem inProgress = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/idempotency-conflict","status":409,"reason":"in_progress"}""")!;

        Assert.Null(WriteRetryPolicy.NextDelay(
            1, HttpStatusCode.TooManyRequests, null, TimeSpan.FromSeconds(31), noResponse: false, WriteReplay.NotProcessedOnly));
        Assert.Equal(
            TimeSpan.FromSeconds(30),
            WriteRetryPolicy.NextDelay(
                1, HttpStatusCode.TooManyRequests, null, TimeSpan.FromSeconds(30), noResponse: false, WriteReplay.NotProcessedOnly));
        Assert.Null(WriteRetryPolicy.NextDelay(1, HttpStatusCode.Conflict, inProgress, null, noResponse: false, WriteReplay.NotProcessedOnly));
        Assert.Equal(
            TimeSpan.FromSeconds(2),
            WriteRetryPolicy.NextDelay(1, HttpStatusCode.Conflict, inProgress, null, noResponse: false, WriteReplay.Safe));
    }

    [Fact]
    public async Task A_write_that_is_not_repeat_safe_is_not_sent_again_after_a_missing_answer()
    {
        using FakeHttpMessageHandler handler = Script(Refused, Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        CliException error = await Assert.ThrowsAsync<CliException>(() => PostAsync(client, Key, WriteReplay.NotProcessedOnly));

        Assert.Equal("Cannot reach the Kyberware server at https://kyberware.test: the connection was refused.", error.Message);
        Assert.Single(handler.Requests);
        Assert.Empty(_delays);
        Assert.False(error.RequestNotSent);
    }

    [Fact]
    public async Task A_write_that_is_not_repeat_safe_is_not_sent_again_after_a_gateway_failure()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.ServiceUnavailable), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => PostAsync(client, Key, WriteReplay.NotProcessedOnly));

        Assert.Equal(503, failure.StatusCode);
        Assert.Single(handler.Requests);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task A_write_that_is_not_repeat_safe_waits_out_a_rate_limit_with_the_same_key_and_body()
    {
        using FakeHttpMessageHandler handler = Script(() => Problem(HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited), Created);
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        TenantResponse tenant = await PostAsync(client, Key, WriteReplay.NotProcessedOnly);

        Assert.Equal("acme", tenant.Slug);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
        Assert.All(handler.Requests, request => Assert.Equal(handler.Requests[0].Body, request.Body));
        Assert.Equal(2, _messages.Distinct().Count());
        Assert.Equal(new[] { TimeSpan.FromSeconds(5) }, _delays);
    }

    [Fact]
    public async Task The_bodiless_sends_take_the_replay_too()
    {
        using FakeHttpMessageHandler handler = Script(() => Status(HttpStatusCode.BadGateway), () => Status(HttpStatusCode.BadGateway));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<KyberwareApiException>(() => client.SendAsync<TenantResponse>(
            HttpMethod.Post,
            "/api/v1/links/7319422148110589953/archive",
            Key,
            TestContext.Current.CancellationToken,
            WriteReplay.NotProcessedOnly));
        await Assert.ThrowsAsync<KyberwareApiException>(() => client.SendAsync(
            HttpMethod.Delete,
            "/api/v1/links/7319422148110589953",
            Key,
            TestContext.Current.CancellationToken,
            WriteReplay.NotProcessedOnly));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task The_body_send_without_an_answer_body_ends_on_a_204()
    {
        using FakeHttpMessageHandler handler = Script(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await SendBodyAsync(client, Key);

        CapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://kyberware.test/api/v1/admin/links/7319422148110589953/quarantine", request.Uri.AbsoluteUri);
        Assert.Equal("""{"slug":"acme","name":"Acme Corp","consent_mode":"aggregate_only"}""", request.Body);
        Assert.Equal("application/json; charset=utf-8", request.ContentType);
        Assert.Equal(Key, request.Headers["Idempotency-Key"]);
        Assert.Equal("Bearer " + Credential, request.Headers["Authorization"]);
    }

    [Fact]
    public async Task The_body_send_without_an_answer_body_ignores_a_200_body()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Json(HttpStatusCode.OK, "{\"anything\":"),
            () => Json(HttpStatusCode.OK, "<html>not json</html>", "text/html"));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await SendBodyAsync(client, Key);
        await SendBodyAsync(client, Key);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task The_body_send_without_an_answer_body_retries_with_the_same_key_and_bytes()
    {
        using FakeHttpMessageHandler handler = Script(
            () => Status(HttpStatusCode.ServiceUnavailable),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await SendBodyAsync(client, Key);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(Key, request.Headers["Idempotency-Key"]));
        Assert.All(handler.Requests, request => Assert.Equal(handler.Requests[0].Body, request.Body));
        Assert.Equal(2, _messages.Distinct().Count());
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, _delays);
    }

    [Fact]
    public async Task The_body_send_without_an_answer_body_reports_a_refusal()
    {
        using FakeHttpMessageHandler handler = Script(() => Problem(HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(() => SendBodyAsync(client, Key));

        Assert.Equal(400, failure.StatusCode);
        Assert.Equal("POST", failure.Method);
        Assert.Equal("/api/v1/admin/links/7319422148110589953/quarantine", failure.Path);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task The_body_send_without_an_answer_body_takes_the_replay()
    {
        using FakeHttpMessageHandler handler = Script(Refused, () => new HttpResponseMessage(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        KyberwareApiClient client = CreateClient(http);

        await Assert.ThrowsAsync<CliException>(() => client.SendAsync(
            HttpMethod.Post,
            "/api/v1/webhooks",
            Body,
            Key,
            TestContext.Current.CancellationToken,
            WriteReplay.NotProcessedOnly));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Idempotency_keys_are_new_guids()
    {
        string first = IdempotencyKeys.New();
        string second = IdempotencyKeys.New();

        Assert.True(Guid.TryParseExact(first, "D", out _));
        Assert.NotEqual(first, second);
    }

    private KyberwareApiClient CreateClient(HttpClient http) =>
        new(
            http,
            Server,
            Credential,
            _log.Add,
            (wait, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _delays.Add(wait);
                return Task.CompletedTask;
            },
            _notices.Add);

    private static Task<TenantResponse> PostAsync(
        KyberwareApiClient client,
        string? idempotencyKey,
        WriteReplay replay = WriteReplay.Safe) =>
        client.SendAsync<CreateTenantRequest, TenantResponse>(
            HttpMethod.Post, "/api/v1/tenants", Body, idempotencyKey, TestContext.Current.CancellationToken, replay);

    /// <summary>A write with a JSON body whose answer has no body to read.</summary>
    private static Task SendBodyAsync(KyberwareApiClient client, string? idempotencyKey) =>
        client.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/links/7319422148110589953/quarantine",
            Body,
            idempotencyKey,
            TestContext.Current.CancellationToken);

    /// <summary>A handler that plays the answers in order, the last one repeating, and records every request message.</summary>
    private FakeHttpMessageHandler Script(params Func<HttpResponseMessage>[] answers)
    {
        int next = 0;
        return new FakeHttpMessageHandler((request, _) =>
        {
            _messages.Add(request);
            Func<HttpResponseMessage> answer = answers[Math.Min(next, answers.Length - 1)];
            next++;
            return Task.FromResult(answer());
        });
    }

    private static HttpResponseMessage Created() => Json(HttpStatusCode.Created, TenantJson);

    private static HttpResponseMessage Ok() => Json(HttpStatusCode.OK, TenantJson);

    private static HttpResponseMessage Refused() =>
        throw new HttpRequestException(
            HttpRequestError.ConnectionError,
            "Connection refused",
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));

    private static HttpResponseMessage Status(HttpStatusCode status) =>
        Json(status, "{\"status\":" + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", "application/problem+json");

    private static HttpResponseMessage Problem(HttpStatusCode status, string type, TimeSpan? retryAfter = null, string? reason = null)
    {
        string body = "{\"type\":\"" + type + "\",\"status\":" + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (reason is null ? string.Empty : ",\"reason\":\"" + reason + "\"") + "}";
        HttpResponseMessage response = Json(status, body, "application/problem+json");
        if (retryAfter is TimeSpan wait)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        }

        return response;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    private static void AssertNoSecret(string? text)
    {
        bool leaked = text is not null
            && (text.Contains(Credential, StringComparison.Ordinal) || text.Contains("S3cretS3cret", StringComparison.Ordinal));
        Assert.False(leaked, "The text carries the credential.");
    }
}
