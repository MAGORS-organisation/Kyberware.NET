using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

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
    /// <summary>The most bytes of a body of the management API.</summary>
    private const int Limit = 1024 * 1024;

    /// <summary>The routes with a smaller limit of their own.</summary>
    private static readonly Dictionary<string, int> SmallerLimits = new(StringComparer.Ordinal)
    {
        ["POST /api/v1/claim-codes"] = 32 * 1024,
        ["POST /api/v1/webhooks"] = 32 * 1024,
    };

    /// <summary>
    /// The routes come from the application and not from a list of this test, so a new route has the limit too. After a release,
    /// a limit for a route that has none would break its clients.
    /// </summary>
    [RequiresDockerFact]
    public async Task ABodyAboveTheLimit_IsPayloadTooLarge_OnEachRouteOfTheManagementApi_WhateverCountsIt()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "real-server", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartServer(
            settings => settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString());
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct);
        List<string> routes = [];
        List<string> refusedKeys = [];
        List<string> different = [];

        foreach (RouteEndpoint endpoint in host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            if (endpoint.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) != true
                || endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes.Contains("application/json") != true)
            {
                continue;
            }

            HttpMethod method = new(endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single());
            string route = $"{method} {endpoint.RoutePattern.RawText.TrimEnd('/')}";
            int limit = SmallerLimits.GetValueOrDefault(route, Limit);
            routes.Add(route);

            foreach ((bool hasKey, bool isChunked) in ((bool, bool)[])[(false, false), (false, true), (true, false), (true, true)])
            {
                string? key = hasKey ? $"refused-{refusedKeys.Count}" : null;
                using HttpResponseMessage tooLarge =
                    await SendAsync(client, credentials, method, PathOf(endpoint.RoutePattern), BodyOf(limit + 1), key, isChunked);

                // For a chunked body, the server also counts the line before each chunk.
                int accepted = isChunked ? limit - (limit / 64) : limit;
                using HttpResponseMessage atTheLimit = await SendAsync(
                    client, credentials, method, PathOf(endpoint.RoutePattern), BodyOf(accepted), hasKey ? "read-" + key : null, isChunked);

                string answers = $"{await DescribeAsync(tooLarge)} | {await DescribeAsync(atTheLimit)}";

                if (answers != $"413 {ProblemCodes.PayloadTooLarge} | 400 {ProblemCodes.ValidationFailed} filler")
                {
                    different.Add($"{route}, {(isChunked ? "chunks" : "a length")}, {(hasKey ? "a key" : "no key")}: {answers}");
                }

                if (key is not null)
                {
                    refusedKeys.Add(key);
                }
            }
        }

        Assert.True(different.Count == 0, string.Join('\n', different));
        Assert.True(routes.Count >= 18, $"Only {routes.Count} routes were found: {string.Join(", ", routes)}");
        Assert.Empty(SmallerLimits.Keys.Except(routes));

        // The client can send a smaller body with the same key.
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM idempotency_records WHERE key = ANY($1)", [refusedKeys.ToArray()], Ct));

        static async Task<string> DescribeAsync(HttpResponseMessage response)
        {
            JsonElement problem = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct));
            IEnumerable<string> errors = problem.TryGetProperty("errors", out JsonElement members)
                ? members.EnumerateObject().Select(member => " " + member.Name)
                : [];

            return $"{(int)response.StatusCode} {problem.GetProperty("type").GetString()}{string.Concat(errors)}";
        }
    }

    /// <summary>
    /// With a key, the control plane reads the body of each request, also on a route that needs none: a stored answer belongs to
    /// exactly one request.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("DELETE", "/api/v1/links/1", false)]
    [InlineData("DELETE", "/api/v1/links/1", true)]
    [InlineData("POST", "/api/v1/links/1/archive", false)]
    [InlineData("POST", "/api/v1/links/1/archive", true)]
    public async Task ABodyThatARouteDoesNotNeed_HasTheLimitToo_WithAKey(string method, string path, bool isChunked)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);

        using HttpResponseMessage tooLarge =
            await SendAsync(client, credentials, new HttpMethod(method), path, BodyOf(Limit + 1), "refused", isChunked);
        using HttpResponseMessage small = await SendAsync(client, credentials, new HttpMethod(method), path, BodyOf(100), "read", isChunked);

        _ = await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge);
        _ = await AssertProblemAsync(small, HttpStatusCode.NotFound, ProblemCodes.NotFound);
        Assert.Equal(
            ["read"], await Sql.StringsAsync(Database.DataSource, "SELECT key FROM idempotency_records", cancellationToken: Ct));
    }

    /// <summary>
    /// An import has a limit for the number of its rows and one for the length of a row. The server has one for the full body,
    /// 30,000,000 bytes, and it would end the import after some of its short links exist.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABulkImport_CanBeLargerThanEachOtherBody(bool isChunked)
    {
        const int rows = 125;
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);
        Guid domainId = await TestSeed.DomainAsync(Database, credentials.TenantId, TestSeed.UniqueHost("real-server"), cancellationToken: Ct);
        string row = $$$"""{"link": {"domain_id": "{{{domainId}}}", "target_url": "https://example.com/"}}""".PadRight(256 * 1024);
        string batch = string.Join('\n', Enumerable.Repeat(row, rows));
        Assert.True(batch.Length > 30_000_000, "The body is not larger than the limit of the server.");

        using HttpResponseMessage response = await SendAsync(
            client, credentials, HttpMethod.Post, "/api/v1/links/bulk", batch, key: null, isChunked, "application/x-ndjson");
        string[] results = (await response.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(rows, results.Length);
        Assert.All(results, result => Assert.Contains("\"ok\":true", result, StringComparison.Ordinal));
        Assert.Equal((long)rows, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links", cancellationToken: Ct));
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
            using HttpResponseMessage one = await SendAsync(client, credentials, HttpMethod.Post, "/api/v1/links", link, key);
            using HttpResponseMessage batch = await SendAsync(
                client, credentials, HttpMethod.Post, "/api/v1/links/bulk", $$"""{"link": {{link}}}""", key, mediaType: "application/x-ndjson");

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

    private KyberwareTestHost<KyberwareControlOptions> StartServer(Action<Dictionary<string, string?>>? configure = null)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(configure);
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
        HttpMethod method,
        string path,
        string body,
        string? key,
        bool isChunked = false,
        string mediaType = "application/json")
    {
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Api-Key", credentials.Token);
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

    /// <summary>A path of the route. No object has these identifiers, but the control plane reads the body first.</summary>
    private static string PathOf(RoutePattern pattern) =>
        "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart { ParameterPolicies: [{ Content: "guid" }] } => Guid.Empty.ToString(),
            _ => "1",
        }))));

    /// <summary>A body with a member that does not exist. The member is at the end, so its error comes only after the full body.</summary>
    private static string BodyOf(int size) => "{" + "\"filler\": 1}".PadLeft(size - 1);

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
