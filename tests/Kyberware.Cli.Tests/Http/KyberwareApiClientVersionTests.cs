using System.Net;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

/// <summary>What the client does with an answer that does not name the API (<see cref="ManagementApiVersion"/>).</summary>
public sealed class KyberwareApiClientVersionTests
{
    private const string TenantPath = "/api/v1/tenants/me";

    private const string TenantJson = """
        {"id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","slug":"acme","name":"Acme Corp","status":"active","consent_mode":"aggregate_only","created_at":"2026-11-30T10:00:00+00:00"}
        """;

    private const string OldProblem = """{"type":"https://kyberware.net/problems/validation-failed","title":"Invalid","status":400,"trace_id":"0HN8:1"}""";

    private readonly List<string> _log = [];

    [Fact]
    public async Task A_read_from_an_older_server_is_refused_although_it_succeeded()
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.OK, TenantJson, "application/json");

        CliException error = await FailAsync(handler, client => client.GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken));

        Assert.Equal("This server is too old for this CLI client.", error.Message);
        Assert.Equal(
            "The server must have version 1.0.0-b1 or later. Update it first, or install the CLI client of the server's release.",
            error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.True(error.IsServerTooOld);
        Assert.False(error.RequestNotSent);
        Assert.Contains(
            "The answer has no Kyberware-Api-Version header: the server is older than 1.0.0-b1, or a proxy removed the header.",
            _log);
    }

    [Theory]
    [InlineData("application/zip")]
    [InlineData("text/csv")]
    [InlineData("text/event-stream")]
    [InlineData("application/vnd.apache.parquet")]
    public async Task A_download_from_an_older_server_is_refused_before_its_first_byte(string mediaType)
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.OK, "data", mediaType);

        CliException error = await FailAsync(handler, client => SendRawAsync(client, HttpMethod.Get, "/api/v1/exports/tenant"));

        Assert.True(error.IsServerTooOld);
    }

    [Fact]
    public async Task The_base_path_of_the_server_changes_nothing()
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.OK, TenantJson, "application/json");

        CliException error = await FailAsync(
            handler,
            client => client.GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken),
            "https://example.com/kyberware/");

        Assert.True(error.IsServerTooOld);
        Assert.Equal("https://example.com/kyberware/api/v1/tenants/me", handler.SingleRequest.Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("text/plain")]
    [InlineData(null)]
    public async Task An_answer_of_another_program_is_not_called_an_older_server(string? mediaType)
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.OK, "<html></html>", mediaType);

        CliException error = await FailAsync(handler, client => client.GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken));

        Assert.False(error.IsServerTooOld);
        Assert.NotEqual(KyberwareApiClient.OldServer, error.Message);
        Assert.DoesNotContain(KyberwareApiClient.NoApiVersionLine, _log);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_refusal_of_an_older_server_says_that_the_server_is_too_old(HttpStatusCode status)
    {
        using FakeHttpMessageHandler handler = Unnamed(status, OldProblem, "application/problem+json");

        CliException read = await FailAsync(handler, client => client.GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken));
        CliException write = await FailAsync(handler, PostAsync);

        Assert.Equal(KyberwareApiClient.OldServer, read.Message);
        Assert.Equal(KyberwareApiClient.OldServer, write.Message);
        Assert.True(write.IsServerTooOld);
        Assert.True(write.RequestNotSent);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", null)]
    [InlineData(HttpStatusCode.NotFound, "<html></html>", "text/html")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"message":"Too many requests."}""", "application/json")]
    [InlineData(HttpStatusCode.Forbidden, """{"type":"about:blank","title":"Forbidden","status":403}""", "application/problem+json")]
    public async Task A_refusal_of_another_program_keeps_its_status(HttpStatusCode status, string body, string? mediaType)
    {
        using FakeHttpMessageHandler handler = Unnamed(status, body, mediaType);
        using HttpClient http = new(handler);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => Client(http).GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken));

        Assert.Equal((int)status, error.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task A_failure_of_the_server_stays_a_failure(HttpStatusCode status)
    {
        using FakeHttpMessageHandler handler = Unnamed(status, OldProblem, "application/problem+json");
        using HttpClient http = new(handler);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => Client(http).GetAsync<TenantResponse>(TenantPath, null, TestContext.Current.CancellationToken));

        Assert.Equal((int)status, error.StatusCode);
    }

    [Fact]
    public async Task A_write_that_an_older_server_made_is_no_error()
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.Created, TenantJson, "application/json");
        using HttpClient http = new(handler);

        TenantResponse tenant = await PostAsync(Client(http));

        Assert.Equal("acme", tenant.Slug);
    }

    [Fact]
    public async Task After_an_attempt_without_an_answer_the_write_may_have_been_made()
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(_ => ++calls == 1
            ? Answer(HttpStatusCode.GatewayTimeout, string.Empty, null)
            : Answer(HttpStatusCode.BadRequest, OldProblem, "application/problem+json"))
        {
            NamesItsApi = false,
        };

        CliException error = await FailAsync(handler, PostAsync);

        Assert.True(error.IsServerTooOld);
        Assert.False(error.RequestNotSent);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task A_path_outside_the_management_api_needs_no_header()
    {
        using FakeHttpMessageHandler handler = Unnamed(HttpStatusCode.OK, TenantJson, "application/json");
        using HttpClient http = new(handler);

        TenantResponse tenant = await Client(http).GetAsync<TenantResponse>("/v1/other", null, TestContext.Current.CancellationToken);

        Assert.Equal("acme", tenant.Slug);
    }

    private static FakeHttpMessageHandler Unnamed(HttpStatusCode status, string body, string? mediaType) =>
        new(_ => Answer(status, body, mediaType)) { NamesItsApi = false };

    private static HttpResponseMessage Answer(HttpStatusCode status, string body, string? mediaType)
    {
        ByteArrayContent content = new(Encoding.UTF8.GetBytes(body));
        if (mediaType is not null)
        {
            content.Headers.ContentType = new(mediaType);
        }

        return new HttpResponseMessage(status) { Content = content };
    }

    private async Task<CliException> FailAsync(
        FakeHttpMessageHandler handler,
        Func<KyberwareApiClient, Task> send,
        string server = "https://kyberware.test")
    {
        using HttpClient http = new(handler, disposeHandler: false);
        return await Assert.ThrowsAsync<CliException>(() => send(Client(http, server)));
    }

    private KyberwareApiClient Client(HttpClient http, string server = "https://kyberware.test") =>
        new(http, new Uri(server), credential: null, _log.Add, (_, _) => Task.CompletedTask);

    private static Task<TenantResponse> PostAsync(KyberwareApiClient client) =>
        client.SendAsync<CreateTenantRequest, TenantResponse>(
            HttpMethod.Post,
            "/api/v1/tenants",
            new CreateTenantRequest { Slug = "acme", Name = "Acme Corp", ConsentMode = "aggregate_only" },
            "0f0e2a63-3c0b-4f3e-9b1e-6a0d1c2b3a4f",
            TestContext.Current.CancellationToken);

    private static async Task SendRawAsync(KyberwareApiClient client, HttpMethod method, string path)
    {
        using HttpRequestMessage request = new(method, path);
        using HttpResponseMessage response = await client.SendRawAsync(request, TestContext.Current.CancellationToken);
    }
}
