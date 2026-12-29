using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// What a request meets only on the real server: a limit for the size of its body, and a header without a value. The host
/// uses Kestrel on a port of the loopback interface, because the test server of the other tests has neither.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class RealServerHttpTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>The limit of a request with an <c>Idempotency-Key</c>.</summary>
    private const int LimitWithAKey = 1024 * 1024;

    /// <summary>The limit of <c>POST /api/v1/webhooks</c>.</summary>
    private const int LimitOfAWebhook = 32 * 1024;

    /// <summary>The limit of <c>POST /api/v1/claim-codes</c>.</summary>
    private const int LimitOfAClaimCode = 32 * 1024;

    /// <summary>The limit of <c>POST /v1/events</c>.</summary>
    private const int LimitOfABatch = 1024 * 1024;

    [RequiresDockerTheory]
    [InlineData("/api/v1/links", LimitWithAKey, "key-1", false)]
    [InlineData("/api/v1/links", LimitWithAKey, "key-1", true)]
    [InlineData("/api/v1/webhooks", LimitOfAWebhook, null, false)]
    [InlineData("/api/v1/webhooks", LimitOfAWebhook, null, true)]
    [InlineData("/api/v1/webhooks", LimitOfAWebhook, "key-1", false)] // A key does not give the route a larger limit.
    [InlineData("/api/v1/webhooks", LimitOfAWebhook, "key-1", true)]
    [InlineData("/api/v1/claim-codes", LimitOfAClaimCode, null, false)]
    [InlineData("/api/v1/claim-codes", LimitOfAClaimCode, null, true)]
    public async Task ABodyAboveTheLimit_IsPayloadTooLarge_WhateverCountsIt(string path, int limit, string? key, bool isChunked)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);

        using HttpResponseMessage tooLarge = await SendAsync(client, credentials, path, BodyOf(limit + 1), key, isChunked);

        await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge);
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM idempotency_records", cancellationToken: Ct));

        // A smaller body reaches the reader of the route, and it finds a member that does not exist. For a chunked body, the
        // server also counts the line before each chunk.
        int accepted = isChunked ? limit - (limit / 64) : limit;
        using HttpResponseMessage atTheLimit = await SendAsync(client, credentials, path, BodyOf(accepted), key, isChunked);

        JsonElement problem = await AssertProblemAsync(atTheLimit, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed);
        Assert.Equal("filler", Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
    }

    /// <summary>After a <c>413</c>, an SDK drops the batch, so the limit is the one of the OpenAPI document.</summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABatchOfEvents_CanHaveOneMebibyte(bool isChunked)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        Guid tenantId = await TestSeed.TenantAsync(Database, "real-server", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("real-server"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        ControlCredentials key = await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct);

        using HttpResponseMessage tooLarge = await SendAsync(
            client, key, "/v1/events", BatchOf(LimitOfABatch + 1), key: null, isChunked, header: "X-Kyberware-Sdk-Key");
        await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge);

        int accepted = isChunked ? LimitOfABatch - (LimitOfABatch / 64) : LimitOfABatch;
        using HttpResponseMessage atTheLimit = await SendAsync(
            client, key, "/v1/events", BatchOf(accepted), key: null, isChunked, header: "X-Kyberware-Sdk-Key");
        Assert.Equal(HttpStatusCode.Accepted, atTheLimit.StatusCode);
    }

    [RequiresDockerFact]
    public async Task AnIdempotencyKeyThatIsEmptyOrTooLong_IsRefused()
    {
        // If the control plane ignored the key, the client would believe that a repetition is safe.
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);
        Guid domainId = await TestSeed.DomainAsync(Database, credentials.TenantId, TestSeed.UniqueHost("real-server"), cancellationToken: Ct);
        string link = $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/"}""";

        foreach (string key in (string[])["", " ", new string('k', 256)])
        {
            using HttpResponseMessage one = await SendAsync(client, credentials, "/api/v1/links", link, key);
            using HttpResponseMessage batch = await SendAsync(
                client, credentials, "/api/v1/links/bulk", $$"""{"link": {{link}}}""", key, mediaType: "application/x-ndjson");

            foreach (HttpResponseMessage response in (HttpResponseMessage[])[one, batch])
            {
                JsonElement problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed);
                Assert.Equal(
                    "An idempotency key has 1 to 255 characters.",
                    problem.GetProperty("errors").GetProperty("Idempotency-Key")[0].GetString());
            }
        }

        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links", cancellationToken: Ct));
    }

    private KyberwareTestHost<KyberwareControlOptions> StartServer()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        host.UseKestrel(0);
        host.StartServer();

        return host;
    }

    private async Task<ControlCredentials> IssueOwnerKeyAsync(KyberwareTestHost<KyberwareControlOptions> host)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "real-server", cancellationToken: Ct);

        return await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
    }

    /// <summary>
    /// A client that waits for the server before it sends a body, however slow the computer is. When the length is too
    /// large, the server answers and closes the connection, and a client that sends in that moment gets no answer.
    /// </summary>
    private static HttpClient ClientOf(KyberwareTestHost<KyberwareControlOptions> host) =>
        new(new DocumentedAnswers { InnerHandler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) } })
        {
            BaseAddress = host.ClientOptions.BaseAddress,
        };

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        ControlCredentials credentials,
        string path,
        string body,
        string? key,
        bool isChunked = false,
        string mediaType = "application/json",
        string header = "X-Api-Key")
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add(header, credentials.Token);
        request.Headers.TransferEncodingChunked = isChunked;

        // With a length, the server answers before it reads the body. See ClientOf.
        request.Headers.ExpectContinue = !isChunked;

        if (key is not null)
        {
            Assert.True(request.Headers.TryAddWithoutValidation("Idempotency-Key", key));
        }

        request.Content = new StringContent(body, Encoding.UTF8, mediaType);

        return await client.SendAsync(request, Ct);
    }

    private static string BodyOf(int size) => Filled("{\"filler\": \"", size, "\"}");

    private static string BatchOf(int size) =>
        Filled("{\"install_id\": \"install\", \"events\": [{\"type\": \"session\", \"properties\": {\"filler\": \"", size, "\"}}]}");

    private static string Filled(string start, int size, string end) => start + new string('x', size - start.Length - end.Length) + end;

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == status, (int)response.StatusCode + ": " + body);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        JsonElement problem = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal(type, problem.GetProperty("type").GetString());

        return problem;
    }
}
