using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The size and the speed of a body, which only the real server knows. After a <c>413</c>, an SDK drops all events of the request.
/// After a <c>408</c>, it sends them again.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class SdkBodyTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>The limit of <c>POST /v1/events</c> in the OpenAPI document.</summary>
    private const int LimitOfABatch = 1024 * 1024;

    /// <summary>The limit of the other SDK routes, as in <c>1.0.0-a3</c>.</summary>
    private const int LimitOfTheOtherRoutes = 128 * 1024;

    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABatchOfEvents_CanHaveOneMebibyte(bool isChunked)
    {
        Installation installation = await InstallAsync();

        Assert.Equal(
            (HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge),
            await installation.SendAsync("/v1/events", BatchOf(LimitOfABatch + 1), isChunked));

        // For a chunked body, the server also counts the line before each chunk.
        int accepted = isChunked ? LimitOfABatch - (LimitOfABatch / 64) : LimitOfABatch;
        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", BatchOf(accepted), isChunked));
    }

    /// <summary>These routes have only some short texts. A larger body would take a place that a full batch of events needs.</summary>
    [RequiresDockerTheory]
    [InlineData("/v1/resolve", """{"install_id": "install", "platform": "ios", """, HttpStatusCode.OK)]
    [InlineData("/v1/resolve-link", """{"install_id": "install", "url": "https://go.example.com/abc", """, HttpStatusCode.OK)]
    [InlineData("/v1/login-hints", """{"login_key": "account", "url": "https://go.example.com/abc", """, HttpStatusCode.Accepted)]
    public async Task TheOtherSdkRoutes_KeepTheirSmallLimit(string path, string start, HttpStatusCode success)
    {
        Installation installation = await InstallAsync();

        // An SDK route ignores a member that it does not know.
        start += "\"filler\": \"";
        Assert.Equal(
            (HttpStatusCode.RequestEntityTooLarge, ProblemCodes.PayloadTooLarge),
            await installation.SendAsync(path, Filled(start, LimitOfTheOtherRoutes + 1, "\"}")));
        Assert.Equal((success, null), await installation.SendAsync(path, Filled(start, LimitOfTheOtherRoutes, "\"}")));
    }

    /// <summary>A phone loses its network in the middle of a request. The batch is small, and it is not lost.</summary>
    [RequiresDockerFact]
    public async Task ABodyThatStopsToArrive_IsNotTooLarge()
    {
        Installation installation = await InstallAsync();
        string batch = BatchOf(2_000);
        using TcpClient phone = new();
        await phone.ConnectAsync(installation.Address.Host, installation.Address.Port, Ct);
        await using NetworkStream connection = phone.GetStream();
        await connection.WriteAsync(
            Encoding.ASCII.GetBytes(
                $"POST /v1/events HTTP/1.1\r\nHost: localhost\r\nX-Kyberware-Sdk-Key: {installation.Key}\r\n"
                + $"Content-Type: application/json\r\nContent-Length: {batch.Length}\r\n\r\n{batch[..^500]}"),
            Ct);

        using StreamReader answer = new(connection);
        Assert.Equal("HTTP/1.1 408 Request Timeout", await answer.ReadLineAsync(Ct));
        string rest = await answer.ReadToEndAsync(Ct);
        Assert.Contains("Content-Type: application/problem+json", rest, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"about:blank\"", rest, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", batch));
    }

    private static string BatchOf(int size) =>
        Filled("{\"install_id\": \"install\", \"events\": [{\"type\": \"session\", \"properties\": {\"filler\": \"", size, "\"}}]}");

    private static string Filled(string start, int size, string end) => start + new string('x', size - start.Length - end.Length) + end;

    private async Task<Installation> InstallAsync()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            replaceServices: static services => services.Configure<KestrelServerOptions>(

                // The default is 5 seconds.
                static server => server.Limits.MinRequestBodyDataRate = new MinDataRate(240, TimeSpan.FromSeconds(2))));
        host.UseKestrel(0);
        host.StartServer();
        Guid tenantId = await TestSeed.TenantAsync(Database, "sdk-body", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("sdk-body"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);

        // The client waits for the server before it sends a body. When the length is too large, the server answers and closes the
        // connection, and a client that sends in that moment gets no answer.
        HttpClient client = new(new DocumentedAnswers { InnerHandler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) } })
        {
            BaseAddress = host.ClientOptions.BaseAddress,
        };

        return new Installation(client, await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct));
    }

    private sealed class Installation(HttpClient client, ControlCredentials key)
    {
        internal Uri Address { get; } = client.BaseAddress!;

        internal string Key { get; } = key.Token;

        /// <summary>Sends a body, and gives the status and the type of the problem.</summary>
        internal async Task<(HttpStatusCode Status, string? Problem)> SendAsync(string path, string body, bool isChunked = false)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri(path, UriKind.Relative));
            request.Headers.Add("X-Kyberware-Sdk-Key", Key);
            request.Headers.TransferEncodingChunked = isChunked;
            request.Headers.ExpectContinue = !isChunked;
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

            return (response.StatusCode, answer.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null);
        }
    }
}
