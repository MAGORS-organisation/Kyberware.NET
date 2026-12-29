using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Contracts;
using Kyberware.Edge.Configuration;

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

    /// <summary>The most bytes of a bulk import.</summary>
    private const int LimitOfAnImport = 64 * 1024 * 1024;

    private const string Import = "/api/v1/links/bulk";
    private const string LinesOfJson = "application/x-ndjson";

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
    /// Each person can send a report without a key, so each person could take the memory that all tenants share. The longest
    /// details that a setting permits still fit, although their JSON has six bytes for each character here.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAbuseReport_HasALimitOfItsOwn_AndTheLongestOneFits(bool isChunked)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer(static settings => settings["Kyberware:Abuse:MaxDetailsLength"] = "20000");
        using HttpClient client = ClientOf(host);
        string domain = TestSeed.UniqueHost("real-server");
        Guid tenantId = await TestSeed.TenantAsync(Database, "real-server", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, domain, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "reported", "https://example.com/", cancellationToken: Ct);
        string report = $$"""
            {
              "url": "{{$"https://{domain}/reported?".PadRight(8_500, 'a')}}",
              "reason": "copyright",
              "details": "{{string.Concat(Enumerable.Repeat("\\u017e", 20_000))}}",
              "reporter_email": "{{"@example.com".PadLeft(320, 'a')}}"
            }
            """;

        using HttpResponseMessage longest = await SendAsync(report);
        using HttpResponseMessage tooLarge = await SendAsync(report.PadRight((128 * 1024) + 1));

        Assert.True(longest.StatusCode == HttpStatusCode.Accepted, await longest.Content.ReadAsStringAsync(Ct));
        _ = await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge);
        Assert.Equal(
            ["20000"], await Sql.StringsAsync(Database.DataSource, "SELECT length(details)::text FROM abuse_reports", cancellationToken: Ct));

        async Task<HttpResponseMessage> SendAsync(string body)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/abuse-reports", UriKind.Relative))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.TransferEncodingChunked = isChunked;
            request.Headers.ExpectContinue = !isChunked;

            return await client.SendAsync(request, Ct);
        }
    }

    /// <summary>The limit of an edge node is for the request line, which does not have the scheme and the host of the address.</summary>
    [RequiresDockerFact]
    public async Task AnAbuseReport_CanHaveTheLongestAddressThatAnEdgeNodeAnswers()
    {
        string domain = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 56), "test");
        string address = $"https://{domain}/reported?".PadRight("https://".Length + domain.Length + 8_192 - "GET  HTTP/1.1\r\n".Length, 'q');
        Guid tenantId = await TestSeed.TenantAsync(Database, "real-server", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, domain, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "reported", "https://example.com/", cancellationToken: Ct);
        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        edge.UseKestrel(0);
        edge.StartServer();
        using HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.Redirect, await VisitAsync(address));
        Assert.Equal(HttpStatusCode.RequestUriTooLong, await VisitAsync(address + "q"));

        using HttpClient control = ClientOf(StartServer());
        using StringContent report = new($$"""{"url": "{{address}}", "reason": "spam"}""", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await control.PostAsync(new Uri("/abuse-reports", UriKind.Relative), report, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM abuse_reports", cancellationToken: Ct));

        async Task<HttpStatusCode> VisitAsync(string address)
        {
            string path = address[$"https://{domain}".Length..];
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(edge.ClientOptions.BaseAddress, path)) { Headers = { Host = domain } };
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgents.DesktopChrome);
            using HttpResponseMessage answer = await client.SendAsync(request, Ct);

            return answer.StatusCode;
        }
    }

    /// <summary>
    /// With a length, the control plane knows the size before it creates a short link. For chunks, the server also counts the line
    /// before each chunk, so its own limit would refuse the second import here.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABulkImport_CanHaveExactlyItsLimit(bool isChunked)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);
        string row = await RowAsync(credentials);
        string blankLine = new string(' ', 65_535) + "\n";
        string batch = row.PadRight(65_535) + "\n" + string.Concat(Enumerable.Repeat(blankLine, (LimitOfAnImport / 65_536) - 1));
        Assert.Equal(LimitOfAnImport, batch.Length);

        // The end is longer than the buffers of the network, so the client can only send it when the server reads it.
        using HttpResponseMessage tooLarge = await SendAsync(
            client, credentials, HttpMethod.Post, Import, batch + batch[^(16 * Limit)..], "too-large", isChunked, LinesOfJson);

        if (isChunked)
        {
            // This client reads the answer only after it has sent the full body.
            string[] ended = await LinesAsync(tooLarge);
            Assert.Equal(2, ended.Length);
            Assert.Contains("\"ok\":true", ended[0], StringComparison.Ordinal);
            Assert.Contains(ProblemCodes.PayloadTooLarge, ended[1], StringComparison.Ordinal);
        }
        else
        {
            _ = await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge);
        }

        long before = await LinksAsync();
        Assert.Equal(isChunked ? 1 : 0, before);

        // An import that is refused does not use its key.
        string key = isChunked ? "at-the-limit" : "too-large";
        using HttpResponseMessage atTheLimit =
            await SendAsync(client, credentials, HttpMethod.Post, Import, batch, key, isChunked, LinesOfJson);

        Assert.Equal(HttpStatusCode.OK, atTheLimit.StatusCode);
        Assert.False(atTheLimit.Headers.Contains("Idempotency-Replayed"));
        Assert.Contains("\"ok\":true", Assert.Single(await LinesAsync(atTheLimit)), StringComparison.Ordinal);
        Assert.Equal(before + 1, await LinksAsync());
    }

    /// <summary>
    /// Without a length, the first short links exist before the control plane knows the size. The client reads the answer while it
    /// sends, and it sends until the connection ends.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("blank lines", 1)]
    [InlineData("a line without an end", 1)]
    [InlineData("rows", 269)]
    public async Task ABulkImportWithoutALength_EndsAtItsLimit_WithAnAnswerToItsEnd(string body, int created)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);
        string row = await RowAsync(credentials);
        string rest = body switch
        {
            // They do not count as rows.
            "blank lines" => new string(' ', 65_535) + "\n",
            "a line without an end" => new string('x', 65_536),

            // The limit is between the end of a short link and the end of its row.
            _ => row.PadRight(250_000) + "\n",
        };

        string[] results = Lines(
            await ImportWithoutAnEndAsync(host.ClientOptions.BaseAddress, credentials, "import", Chunk(row + "\n"), Chunk(rest)));

        Assert.Equal(created + 1, results.Length);
        Assert.All(results[..^1], result => Assert.Contains("\"ok\":true", result, StringComparison.Ordinal));
        BulkLinkResult last = JsonSerializer.Deserialize<BulkLinkResult>(results[^1], WireJson.Options)!;
        Assert.Equal((null, false, ProblemCodes.PayloadTooLarge), (last.Ref, last.Ok, last.Error));
        Assert.Contains("64 MiB", last.Detail, StringComparison.Ordinal);
        Assert.Equal(created, await LinksAsync());

        // The import has ended as each other one: its key has the summary, and the audit log has its entry.
        using HttpResponseMessage repeated =
            await SendAsync(client, credentials, HttpMethod.Post, Import, row, "import", mediaType: LinesOfJson);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $$"""{"created":{{created}},"failed":1}"""),
            await repeated.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            [string.Create(CultureInfo.InvariantCulture, $"{created} 1")],
            await Sql.StringsAsync(
                Database.DataSource,
                "SELECT concat_ws(' ', metadata->>'created', metadata->>'failed') FROM audit_log WHERE action = $1",
                [AuditActions.LinkBulkImported],
                Ct));
    }

    /// <summary>
    /// Most clients read the answer only after they have sent the full body. On a slow network, this takes longer than the 5 seconds
    /// that the server itself waits for the end of a body.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("the size")]
    [InlineData("the number of rows")]
    public async Task AnImportThatEndsAtALimit_GivesItsAnswerAlsoToASlowClient(string limit)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer(static settings => settings["Kyberware:Control:BulkMaxRows"] = "1");
        using HttpClient client = ClientOf(host);
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);
        string row = await RowAsync(credentials) + "\n";
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(Import, UriKind.Relative))
        {
            Content = new SlowContent(limit == "the size" ? row + new string('\n', LimitOfAnImport) : row + row, TimeSpan.FromSeconds(9)),
        };
        request.Headers.Add("X-Api-Key", credentials.Token);

        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        string[] results = await LinesAsync(response);
        Assert.Equal(2, results.Length);
        Assert.Contains("\"ok\":true", results[0], StringComparison.Ordinal);
        Assert.Contains(ProblemCodes.PayloadTooLarge, results[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// Only the server sees the frame of a chunk. Without a limit there, a chunk with an extension without an end would hold one of
    /// the two imports of the tenant for hours.
    /// </summary>
    [RequiresDockerFact]
    public async Task ABulkImport_EndsAlsoInTheFrameOfAChunk()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartServer();
        ControlCredentials credentials = await IssueOwnerKeyAsync(host);

        // The server ends a slow body too. After these blank lines, the average is fast enough for some minutes.
        byte[] start = [.. Chunk(await RowAsync(credentials) + "\n"), .. Chunk(new string('\n', 65_536)), .. "1;"u8];

        Exception? end = await Record.ExceptionAsync(() => ImportWithoutAnEndAsync(
            host.ClientOptions.BaseAddress, credentials, "import", start, Encoding.ASCII.GetBytes(new string('x', 65_536))));

        Assert.IsType<IOException>(end);

        // The import did not finish, so the client can send it again with the same key.
        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM idempotency_records", cancellationToken: Ct) == 0,
            "the import to give its key back",
            Ct);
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

    /// <summary>
    /// Sends an import without a length and without an end, and reads its answer at the same time. An HttpClient reads the answer
    /// only after it has sent the full body.
    /// </summary>
    /// <param name="server">The address of the server.</param>
    /// <param name="credentials">The API key.</param>
    /// <param name="key">The idempotency key.</param>
    /// <param name="start">The first bytes after the headers.</param>
    /// <param name="rest">The bytes that the client then sends again and again, until the connection ends.</param>
    /// <returns>The body of the answer.</returns>
    /// <exception cref="IOException">The connection ended before the answer did.</exception>
    private static async Task<string> ImportWithoutAnEndAsync(
        Uri server, ControlCredentials credentials, string key, byte[] start, byte[] rest)
    {
        using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromMinutes(1));
        using TcpClient tcp = new();
        await tcp.ConnectAsync(server.Host, server.Port, patience.Token);
        await using NetworkStream connection = tcp.GetStream();
        Task sending = SendAsync();

        try
        {
            return await ReadAsync();
        }
        finally
        {
            tcp.Close();
            _ = await Record.ExceptionAsync(() => sending);
        }

        async Task SendAsync()
        {
            await connection.WriteAsync(
                Encoding.ASCII.GetBytes(
                    $"POST {Import} HTTP/1.1\r\nHost: {server.Authority}\r\nX-Api-Key: {credentials.Token}\r\n"
                    + $"Idempotency-Key: {key}\r\nContent-Type: {LinesOfJson}\r\nTransfer-Encoding: chunked\r\n\r\n"),
                patience.Token);
            await connection.WriteAsync(start, patience.Token);

            while (true)
            {
                await connection.WriteAsync(rest, patience.Token);
            }
        }

        async Task<string> ReadAsync()
        {
            using StreamReader reader = new(connection, Encoding.UTF8, leaveOpen: true);
            Assert.Equal("HTTP/1.1 200 OK", await LineAsync());

            while (await LineAsync() is not "")
            {
                // A header.
            }

            StringBuilder text = new();

            while (int.Parse(await LineAsync(), NumberStyles.HexNumber, CultureInfo.InvariantCulture) is > 0 and int size)
            {
                char[] chunk = new char[size];
                Assert.Equal(size, await reader.ReadBlockAsync(chunk, patience.Token));
                Assert.Empty(await LineAsync());
                _ = text.Append(chunk);
            }

            return text.ToString();

            async Task<string> LineAsync() => await reader.ReadLineAsync(patience.Token) ?? throw new IOException("The connection is closed.");
        }
    }

    /// <summary>
    /// The lines of an import without a length. After the first ones, the client sends about 2 KB in a second. The server ends a body
    /// that is slower than 240 bytes in a second.
    /// </summary>
    private sealed class SlowContent : HttpContent
    {
        private readonly byte[] _start;
        private readonly TimeSpan _time;

        internal SlowContent(string start, TimeSpan time)
        {
            _start = Encoding.ASCII.GetBytes(start);
            _time = time;
            Headers.ContentType = new(LinesOfJson);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(_start, Ct);

            for (int i = 0; i < 20; i++)
            {
                await stream.FlushAsync(Ct);
                await Task.Delay(_time / 20, Ct);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("\n".PadLeft(1024)), Ct);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }
    }

    private static byte[] Chunk(string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);

        return [.. Encoding.ASCII.GetBytes(bytes.Length.ToString("X", CultureInfo.InvariantCulture) + "\r\n"), .. bytes, .. "\r\n"u8];
    }

    /// <summary>A row of an import that creates a short link.</summary>
    private async Task<string> RowAsync(ControlCredentials credentials)
    {
        Guid domainId = await TestSeed.DomainAsync(Database, credentials.TenantId, TestSeed.UniqueHost("real-server"), cancellationToken: Ct);

        return $$$"""{"link": {"domain_id": "{{{domainId}}}", "target_url": "https://example.com/"}}""";
    }

    private static async Task<string[]> LinesAsync(HttpResponseMessage response) => Lines(await response.Content.ReadAsStringAsync(Ct));

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private Task<long> LinksAsync() => Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM links", cancellationToken: Ct);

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
