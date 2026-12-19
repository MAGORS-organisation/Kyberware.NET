using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

public sealed class KyberwareApiClientTests
{
    private const string Credential = "kyberware_Ab12Cd34_S3cretS3cretS3cretS3cretS3cretS3cretS3cretAb";

    private const string TenantJson = """
        {"id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","slug":"acme","name":"Acme Corp","status":"active","consent_mode":"aggregate_only","created_at":"2026-11-30T10:00:00+00:00"}
        """;

    private static readonly Uri Server = new("https://kyberware.test");

    [Fact]
    public async Task GetAsync_reads_a_snake_case_body()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        TenantResponse tenant = await client.GetAsync<TenantResponse>(
            "/api/v1/tenants/me", null, TestContext.Current.CancellationToken);

        Assert.Equal(new Guid("0193a7c2-5b1e-7c3d-9f00-1234567890ab"), tenant.Id);
        Assert.Equal("acme", tenant.Slug);
        Assert.Equal("Acme Corp", tenant.Name);
        Assert.Equal("active", tenant.Status);
        Assert.Equal("aggregate_only", tenant.ConsentMode);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero), tenant.CreatedAt);

        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://kyberware.test/api/v1/tenants/me", request.Uri.AbsoluteUri);
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task GetAsync_reads_the_shared_auth_config_contract_anonymously()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(
            HttpStatusCode.OK,
            """{"oidc_enabled":true,"authority":"https://id.example.com/realms/kyberware","client_id":"kyberware-cli","scopes":["openid","profile"]}"""));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, credential: null);

        AuthConfigResponse config = await client.GetAsync<AuthConfigResponse>(
            "/api/v1/auth/config", null, TestContext.Current.CancellationToken);

        Assert.True(config.OidcEnabled);
        Assert.Equal("https://id.example.com/realms/kyberware", config.Authority);
        Assert.Equal("kyberware-cli", config.ClientId);
        Assert.Null(config.Audience);
        Assert.Equal(new[] { "openid", "profile" }, config.Scopes);
        Assert.False(handler.SingleRequest.Headers.TryGetValue("Authorization", out _));
    }

    [Fact]
    public async Task Sends_the_credential_as_a_bearer_token_and_no_other_credential_header()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        await client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken);

        CapturedRequest request = handler.SingleRequest;
        AssertBearerCredential(request);
        Assert.False(request.Headers.TryGetValue("X-Api-Key", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Sends_no_authorization_header_without_a_credential(string? credential)
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, credential);

        await client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken);

        CapturedRequest request = handler.SingleRequest;
        Assert.False(request.Headers.TryGetValue("Authorization", out _));
        Assert.False(request.Headers.TryGetValue("X-Api-Key", out _));
    }

    [Fact]
    public async Task Sends_the_user_agent_and_accepts_json()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        await client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken);

        CapturedRequest request = handler.SingleRequest;
        Assert.Equal("kyberware-cli/" + CliApplication.ProductVersion, request.Headers["User-Agent"]);
        Assert.Equal("application/json", request.Headers["Accept"]);
    }

    [Fact]
    public async Task SendAsync_writes_a_snake_case_body_with_the_idempotency_key()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.Created, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        CreateTenantRequest body = new() { Slug = "acme", Name = "Acme Corp", ConsentMode = "aggregate_only" };

        TenantResponse tenant = await client.SendAsync<CreateTenantRequest, TenantResponse>(
            HttpMethod.Post, "/api/v1/tenants", body, "0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f", TestContext.Current.CancellationToken);

        Assert.Equal("acme", tenant.Slug);
        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("""{"slug":"acme","name":"Acme Corp","consent_mode":"aggregate_only"}""", request.Body);
        Assert.Equal("application/json; charset=utf-8", request.ContentType);
        Assert.Equal("0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f", request.Headers["Idempotency-Key"]);
        AssertBearerCredential(request);
    }

    [Fact]
    public async Task SendAsync_without_a_body_sends_no_idempotency_key_when_none_is_given()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        await client.SendAsync(
            HttpMethod.Delete, "/api/v1/api-keys/0193a7c2-5b1e-7c3d-9f00-1234567890ab", null, TestContext.Current.CancellationToken);

        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.False(request.Headers.TryGetValue("Idempotency-Key", out _));
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task Query_parameters_are_escaped_and_null_values_are_left_out()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, """{"items":[]}"""));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        Dictionary<string, string?> query = new()
        {
            ["limit"] = "50",
            ["search"] = "summer sale & more",
            ["cursor"] = null,
        };

        JsonElement page = await client.GetAsync<JsonElement>("/api/v1/links", query, TestContext.Current.CancellationToken);

        Assert.Equal(JsonValueKind.Object, page.ValueKind);
        Uri uri = handler.SingleRequest.Uri;
        Assert.Equal("/api/v1/links", uri.AbsolutePath);
        Assert.Equal("?limit=50&search=summer%20sale%20%26%20more", uri.Query);
    }

    [Fact]
    public async Task A_base_path_on_the_server_address_is_kept()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, new Uri("https://kyberware.test/kyb/"), Credential);

        await client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken);

        Assert.Equal("https://kyberware.test/kyb/api/v1/tenants/me", handler.SingleRequest.Uri.AbsoluteUri);
        Assert.Equal("https://kyberware.test/kyb", client.ServerDisplayName);
    }

    [Fact]
    public async Task A_kyberware_problem_document_is_parsed()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.BadRequest,
            """
            {"type":"https://kyberware.net/problems/validation-failed","title":"The request failed validation.","status":400,
             "detail":"The page size must be between 1 and 200.",
             "errors":{"limit":["The page size must be between 1 and 200."],"grain":["Unknown grain.","Use hour, day, week or month."]},
             "trace_id":"0HN8ABCDEF:00000001"}
            """,
            "application/problem+json"));

        Assert.Equal(400, failure.StatusCode);
        Assert.Equal("GET", failure.Method);
        Assert.Equal("/api/v1/tenants/me", failure.Path);
        ApiProblem? problem = failure.Problem;
        Assert.NotNull(problem);
        Assert.Equal(ProblemCodes.ValidationFailed, problem.Type);
        Assert.Equal("The request failed validation.", problem.Title);
        Assert.Equal(400, problem.Status);
        Assert.Equal("The page size must be between 1 and 200.", problem.Detail);
        Assert.Equal("0HN8ABCDEF:00000001", problem.TraceId);
        Assert.Equal(new[] { "The page size must be between 1 and 200." }, problem.Errors["limit"]);
        Assert.Equal(new[] { "Unknown grain.", "Use hour, day, week or month." }, problem.Errors["grain"]);
        Assert.Empty(problem.Extensions);
        Assert.Null(failure.RetryAfter);
    }

    [Fact]
    public async Task A_framework_401_body_with_an_rfc_9110_type_is_parsed_and_translated_by_status()
    {
        KyberwareApiException failure = await FailAsync(_ =>
        {
            HttpResponseMessage response = Json(
                HttpStatusCode.Unauthorized,
                """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"traceId":"00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"}""",
                "application/problem+json");
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer"));
            return response;
        });

        Assert.Equal(401, failure.StatusCode);
        ApiProblem? problem = failure.Problem;
        Assert.NotNull(problem);
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.2", problem.Type);
        Assert.Equal("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01", problem.TraceId);

        CliError error = ProblemTranslator.Translate(failure);
        Assert.Equal(ProblemTranslator.UnauthorizedMessage, error.Message);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
    }

    [Fact]
    public async Task A_framework_403_body_is_translated_by_status()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.Forbidden,
            """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.4","title":"Forbidden","status":403,"trace_id":"0HN8:2"}""",
            "application/problem+json"));

        CliError error = ProblemTranslator.Translate(failure);

        Assert.Equal(ProblemTranslator.ForbiddenMessage, error.Message);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("0HN8:2", failure.Problem?.TraceId);
    }

    [Fact]
    public async Task A_problem_in_a_plain_json_body_is_parsed()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.NotFound,
            """{"type":"https://kyberware.net/problems/not-found","title":"The resource does not exist.","status":404,"detail":"There is no key with that identifier.","trace_id":"t-404"}"""));

        Assert.Equal(404, failure.StatusCode);
        ApiProblem? problem = failure.Problem;
        Assert.NotNull(problem);
        Assert.Equal(ProblemTranslator.NotFound, problem.Type);
        Assert.Equal("There is no key with that identifier.", problem.Detail);
        Assert.Equal("t-404", problem.TraceId);
    }

    [Fact]
    public async Task An_empty_error_body_leaves_the_problem_empty()
    {
        KyberwareApiException failure = await FailAsync(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.Equal(404, failure.StatusCode);
        Assert.Null(failure.Problem);
        Assert.Equal(ExitCodes.NotFound, ProblemTranslator.Translate(failure).ExitCode);
    }

    [Fact]
    public async Task A_non_json_error_body_leaves_the_problem_empty()
    {
        KyberwareApiException failure = await FailAsync(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html><body>502 Bad Gateway</body></html>", Encoding.UTF8, "text/html"),
        });

        Assert.Equal(502, failure.StatusCode);
        Assert.Null(failure.Problem);
        Assert.Equal(ExitCodes.ServerError, ProblemTranslator.Translate(failure).ExitCode);
    }

    [Fact]
    public async Task Unknown_extension_members_are_kept()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.Conflict,
            """
            {"type":"https://kyberware.net/problems/idempotency-conflict","title":"The credential was already issued; its secret cannot be shown again.",
             "status":409,"issued_id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","issued_prefix":"Ab12Cd34","reason":"one_time_secret","trace_id":"t-409"}
            """,
            "application/problem+json"));

        ApiProblem? problem = failure.Problem;
        Assert.NotNull(problem);
        Assert.Equal("one_time_secret", problem.GetExtensionString("reason"));
        Assert.Equal("0193a7c2-5b1e-7c3d-9f00-1234567890ab", problem.GetExtensionString("issued_id"));
        Assert.Equal("Ab12Cd34", problem.GetExtensionString("issued_prefix"));
        Assert.False(problem.Extensions.TryGetValue("trace_id", out _));
        Assert.Empty(problem.Errors);
    }

    [Fact]
    public async Task Retry_after_in_delta_seconds_is_read()
    {
        KyberwareApiException failure = await FailAsync(request =>
        {
            HttpResponseMessage response = Json(
                HttpStatusCode.TooManyRequests,
                """{"type":"https://kyberware.net/problems/rate-limited","title":"Too many requests.","status":429}""",
                "application/problem+json");
            _ = response.Headers.TryAddWithoutValidation("Retry-After", "12");
            return response;
        });

        Assert.Equal(429, failure.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(12), failure.RetryAfter);
        Assert.Contains("Try again in 12 seconds.", ProblemTranslator.Translate(failure).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_after_as_an_http_date_is_measured_from_the_response_date()
    {
        KyberwareApiException failure = await FailAsync(request =>
        {
            HttpResponseMessage response = Json(
                HttpStatusCode.ServiceUnavailable,
                """{"type":"https://kyberware.net/problems/dependency-unavailable","title":"Unavailable","status":503}""",
                "application/problem+json");
            _ = response.Headers.TryAddWithoutValidation("Date", "Mon, 30 Nov 2026 12:00:00 GMT");
            _ = response.Headers.TryAddWithoutValidation("Retry-After", "Mon, 30 Nov 2026 12:01:30 GMT");
            return response;
        });

        Assert.Equal(TimeSpan.FromSeconds(90), failure.RetryAfter);
    }

    [Fact]
    public async Task A_missing_retry_after_is_null()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.TooManyRequests,
            """{"type":"https://kyberware.net/problems/too-many-streams","status":429}""",
            "application/problem+json"));

        Assert.Null(failure.RetryAfter);
    }

    [Fact]
    public async Task The_date_of_a_problem_answer_is_the_server_date()
    {
        KyberwareApiException failure = await FailAsync(_ =>
        {
            HttpResponseMessage response = Json(
                HttpStatusCode.BadRequest,
                """{"type":"https://kyberware.net/problems/validation-failed","status":400,"errors":{"from":["The start is too far in the past."]}}""",
                "application/problem+json");
            response.Headers.Date = new DateTimeOffset(2026, 12, 1, 11, 55, 0, TimeSpan.Zero);
            return response;
        });

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 11, 55, 0, TimeSpan.Zero), failure.ServerDate);
    }

    [Fact]
    public async Task An_answer_without_a_date_has_no_server_date()
    {
        KyberwareApiException failure = await FailAsync(_ => Json(
            HttpStatusCode.ServiceUnavailable,
            """{"type":"https://kyberware.net/problems/dependency-unavailable","status":503}""",
            "application/problem+json"));

        Assert.Null(failure.ServerDate);
        Assert.Null(new KyberwareApiException("The Kyberware server refused the request.").ServerDate);
        Assert.Null(new KyberwareApiException("GET", "/api/v1/tenants/me", 503, null, null).ServerDate);
    }

    [Fact]
    public void ReadRetryAfter_measures_a_date_from_now_when_the_response_has_no_date()
    {
        DateTimeOffset now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        using HttpResponseMessage future = new(HttpStatusCode.TooManyRequests);
        future.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddMinutes(2));
        using HttpResponseMessage past = new(HttpStatusCode.TooManyRequests);
        past.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddMinutes(-2));
        using HttpResponseMessage none = new(HttpStatusCode.TooManyRequests);
        using HttpResponseMessage invalid = new(HttpStatusCode.TooManyRequests);
        _ = invalid.Headers.TryAddWithoutValidation("Retry-After", "soon");

        Assert.Equal(TimeSpan.FromMinutes(2), KyberwareApiClient.ReadRetryAfter(future.Headers, now));
        Assert.Equal(TimeSpan.Zero, KyberwareApiClient.ReadRetryAfter(past.Headers, now));
        Assert.Null(KyberwareApiClient.ReadRetryAfter(none.Headers, now));
        Assert.Null(KyberwareApiClient.ReadRetryAfter(invalid.Headers, now));
    }

    [Fact]
    public async Task A_refused_connection_is_a_server_error_without_the_credential()
    {
        List<string> log = [];
        using FakeHttpMessageHandler handler = new((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException(
                HttpRequestError.ConnectionError,
                "Connection refused while sending Bearer " + Credential,
                new SocketException((int)SocketError.ConnectionRefused))));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential, log.Add);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot reach the Kyberware server at https://kyberware.test: the connection was refused.", error.Message);
        AssertNoSecret(error.Message);
        AssertNoSecret(error.Hint);
        AssertNoSecret(error.ToString());
        string line = Assert.Single(log);
        Assert.StartsWith("GET /api/v1/tenants/me → failed: the connection was refused (", line, StringComparison.Ordinal);
        AssertNoSecret(line);
    }

    [Fact]
    public async Task An_unresolvable_host_is_a_server_error()
    {
        using FakeHttpMessageHandler handler = new((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.")));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot reach the Kyberware server at https://kyberware.test: the host name could not be resolved.", error.Message);
    }

    [Fact]
    public async Task A_timeout_is_a_server_error_without_the_credential()
    {
        using FakeHttpMessageHandler handler = new(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        KyberwareApiClient client = new(http, Server, Credential);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot reach the Kyberware server at https://kyberware.test: the request timed out.", error.Message);
        AssertNoSecret(error.ToString());
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_reported_as_a_timeout()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.OK, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        using CancellationTokenSource cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, cancellation.Token));
    }

    [Fact]
    public async Task The_verbose_log_shows_the_request_line_and_status_but_no_header_value()
    {
        List<string> log = [];
        using FakeHttpMessageHandler handler = new(_ => Json(HttpStatusCode.Created, TenantJson));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential, log.Add);
        CreateTenantRequest body = new() { Slug = "acme", Name = "Acme Corp" };

        await client.SendAsync<CreateTenantRequest, TenantResponse>(
            HttpMethod.Post, "/api/v1/tenants", body, "idem-7d1f6c2e", TestContext.Current.CancellationToken);

        string line = Assert.Single(log);
        Assert.Matches(@"^POST /api/v1/tenants → 201 \(\d+ ms\)$", line);
        AssertNoSecret(line);
        Assert.DoesNotContain("Bearer", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("idem-7d1f6c2e", line, StringComparison.Ordinal);
        Assert.DoesNotContain("kyberware-cli/", line, StringComparison.Ordinal);
        Assert.DoesNotContain("application/json", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_api_failure_never_carries_the_credential()
    {
        List<string> log = [];
        using FakeHttpMessageHandler handler = new(_ => Json(
            HttpStatusCode.Unauthorized,
            """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401}""",
            "application/problem+json"));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential, log.Add);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        AssertNoSecret(failure.Message);
        AssertNoSecret(failure.ToString());
        AssertNoSecret(failure.Problem?.ToString());
        AssertNoSecret(client.ToString());
        AssertNoSecret(string.Join("\n", log));
        CliError error = ProblemTranslator.Translate(failure);
        AssertNoSecret(error.Message);
        AssertNoSecret(error.Hint);
        AssertNoSecret(error.ToString());
    }

    [Fact]
    public async Task A_success_answer_that_is_not_json_names_the_address_as_the_problem()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!doctype html><title>Not the API</title>", Encoding.UTF8, "text/html"),
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, new Uri("https://kyberware.test/nope"), Credential);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "The server at https://kyberware.test/nope does not answer like a Kyberware server: GET /nope/api/v1/tenants/me returned text/html instead of JSON.",
            error.Message);
        Assert.Equal(KyberwareApiClient.ServerAddressHint, error.Hint);
        Assert.IsType<NotJsonResponseException>(error.InnerException);
        Assert.DoesNotContain("version", error.Message + error.Hint, StringComparison.Ordinal);
        AssertNoSecret(error.Message);
        AssertNoSecret(error.Hint);
    }

    [Fact]
    public async Task A_success_answer_with_json_that_does_not_parse_cannot_be_read()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"slug\": ", Encoding.UTF8, "application/json"),
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Contains("with a response this version of the CLI cannot read", error.Message, StringComparison.Ordinal);
        Assert.IsNotType<NotJsonResponseException>(error.InnerException);
    }

    [Theory]
    [InlineData("application/json", true)]
    [InlineData("Application/JSON", true)]
    [InlineData("application/problem+json", true)]
    [InlineData("application/vnd.kyberware+json", true)]
    [InlineData("text/json", true)]
    [InlineData("text/html", false)]
    [InlineData("text/plain", false)]
    [InlineData("application/octet-stream", false)]
    public void Json_media_types_are_recognised(string mediaType, bool json) =>
        Assert.Equal(json, KyberwareApiClient.IsJsonMediaType(mediaType));

    [Fact]
    public async Task SendRawAsync_resolves_a_relative_uri_and_applies_the_standard_headers()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"ok\":true}\n", Encoding.UTF8, "application/x-ndjson"),
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("api/v1/links/bulk", UriKind.Relative))
        {
            Content = new StringContent("{\"target_url\":\"https://example.com\"}\n", Encoding.UTF8, "application/x-ndjson"),
        };
        request.Headers.Add("X-Api-Key", "a-second-credential");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));

        using HttpResponseMessage response = await client.SendRawAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"ok\":true}\n", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        CapturedRequest sent = handler.SingleRequest;
        Assert.Equal("https://kyberware.test/api/v1/links/bulk", sent.Uri.AbsoluteUri);
        AssertBearerCredential(sent);
        Assert.False(sent.Headers.TryGetValue("X-Api-Key", out _));
        Assert.Equal("application/x-ndjson", sent.Headers["Accept"]);
        Assert.Equal("kyberware-cli/" + CliApplication.ProductVersion, sent.Headers["User-Agent"]);
    }

    [Fact]
    public async Task SendRawAsync_refuses_a_request_to_another_server()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("https://elsewhere.test/api/v1/tenants/me"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => client.SendRawAsync(request, TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SendRawAsync_turns_an_error_status_into_an_api_exception()
    {
        using FakeHttpMessageHandler handler = new(_ => Json(
            HttpStatusCode.Conflict,
            """{"type":"https://kyberware.net/problems/idempotency-conflict","status":409,"title":"Busy"}""",
            "application/problem+json"));
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/links/bulk", UriKind.Relative));

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.SendRawAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(409, failure.StatusCode);
        Assert.Equal("POST", failure.Method);
        Assert.Equal("/api/v1/links/bulk", failure.Path);
        Assert.Equal(ProblemCodes.IdempotencyConflict, failure.Problem?.Type);
    }

    [Theory]
    [InlineData(HttpStatusCode.PermanentRedirect, "https://kyberware.test/api/v1/tenants/me", " to https://kyberware.test.")]
    [InlineData(HttpStatusCode.Found, "https://other.example.test:8443/login?next=/api", " to https://other.example.test:8443.")]
    [InlineData(HttpStatusCode.MovedPermanently, "/elsewhere/api/v1/tenants/me", " to https://kyberware.test.")]
    [InlineData(HttpStatusCode.TemporaryRedirect, null, ".")]
    public async Task A_redirect_is_reported_and_never_followed(HttpStatusCode status, string? location, string target)
    {
        using FakeHttpMessageHandler handler = new(_ =>
        {
            HttpResponseMessage response = new(status);
            if (location is not null)
            {
                response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            }

            return response;
        });
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Contains("redirected the request" + target, error.Message, StringComparison.Ordinal);
        Assert.Contains("does not follow redirects", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("next=", error.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
        AssertNoSecret(error.Message);
        AssertNoSecret(error.Hint);
    }

    [Fact]
    public void The_process_client_does_not_follow_redirects()
    {
        using SocketsHttpHandler handler = CliServices.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
    }

    [Theory]
    [InlineData("/relative/path", UriKind.Relative)]
    [InlineData("ftp://kyberware.test", UriKind.Absolute)]
    [InlineData("https://admin:hunter2@kyberware.test", UriKind.Absolute)]
    public void The_server_address_must_be_an_absolute_http_url_without_user_information(string address, UriKind kind)
    {
        using HttpClient http = new();

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new KyberwareApiClient(http, new Uri(address, kind), Credential));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_credential_that_cannot_be_sent_in_a_header_is_refused_without_echoing_it()
    {
        using HttpClient http = new();
        const string Broken = "kyberware_Ab12Cd34_secret\r\nX-Injected: yes";

        CliException error = Assert.Throws<CliException>(() => new KyberwareApiClient(http, Server, Broken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Injected", error.Message, StringComparison.Ordinal);
    }

    private static async Task<KyberwareApiException> FailAsync(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        using FakeHttpMessageHandler handler = new(respond);
        using HttpClient http = new(handler);
        KyberwareApiClient client = new(http, Server, Credential);

        return await Assert.ThrowsAsync<KyberwareApiException>(
            () => client.GetAsync<TenantResponse>("/api/v1/tenants/me", null, TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    // Both helpers report a failure without printing the credential into the test output.
    private static void AssertNoSecret(string? text)
    {
        bool leaked = text is not null
            && (text.Contains(Credential, StringComparison.Ordinal) || text.Contains("S3cretS3cret", StringComparison.Ordinal));
        Assert.False(leaked, "The text carries the credential.");
    }

    private static void AssertBearerCredential(CapturedRequest request)
    {
        bool isBearer = request.Headers.TryGetValue("Authorization", out string? value)
            && string.Equals(value, "Bearer " + Credential, StringComparison.Ordinal);
        Assert.True(isBearer, "The Authorization header does not carry the credential as a bearer token.");
    }
}
