using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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

    /// <summary>
    /// An operator can permit more. The server keeps only 1 MiB of a body that nobody has read, and the control plane waits until a
    /// large body is complete.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABatchOfEvents_CanBeLargerThanTheBufferOfTheServer(bool isChunked)
    {
        Installation installation = await InstallAsync(
            configure: static settings => settings["Kyberware:Attribution:MaxRequestBytes"] = (4 * LimitOfABatch).ToString(CultureInfo.InvariantCulture));

        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", BatchOf(3 * LimitOfABatch), isChunked));
    }

    /// <summary>One event can be as large as a full batch, and each person who has the app can send it. Each event stays in the database.</summary>
    [RequiresDockerFact]
    public async Task ALargeBatchWithOneEvent_CostsItsNetworkAsMuchAsAFullBatch()
    {
        Installation installation = await InstallAsync(
            configure: static settings => settings["Kyberware:RateLimits:EventsPerNetworkPerMinute"] = "150");

        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", BatchOf(LimitOfABatch)));
        Assert.Equal(
            (HttpStatusCode.TooManyRequests, ProblemCodes.RateLimited), await installation.SendAsync("/v1/events", BatchOf(LimitOfABatch)));
        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", BatchOf(2_000)));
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

        AssertRequestTimeout(await installation.SendPartAsync(batch, batch.Length - 500));
        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", batch));
    }

    /// <summary>
    /// The server ends only a body that arrives with less than 240 bytes in one second. A large body has a place, and one client
    /// must not keep all places of its network. Such a body is no error of the server.
    /// </summary>
    [RequiresDockerFact]
    public async Task ALargeBodyThatDoesNotEnd_GivesItsPlaceBackAfterOneMinute()
    {
        using ServerErrors errors = new();
        Installation installation = await InstallAsync(new FastMinute(), errors);
        string batch = BatchOf(LimitOfABatch);

        foreach (string answer in await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => installation.SendPartAsync(batch, batch.Length / 2))))
        {
            AssertRequestTimeout(answer);
        }

        Assert.Equal((HttpStatusCode.Accepted, null), await installation.SendAsync("/v1/events", batch));
        Assert.Empty(errors.Lines);
    }

    private static void AssertRequestTimeout(string answer)
    {
        Assert.StartsWith("HTTP/1.1 408 Request Timeout\r\n", answer, StringComparison.Ordinal);
        Assert.Contains("\r\nContent-Type: application/problem+json\r\n", answer, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"about:blank\"", answer, StringComparison.Ordinal);
    }

    private static string BatchOf(int size) =>
        Filled("{\"install_id\": \"install\", \"events\": [{\"type\": \"session\", \"properties\": {\"filler\": \"", size, "\"}}]}");

    private static string Filled(string start, int size, string end) => start + new string('x', size - start.Length - end.Length) + end;

    private async Task<Installation> InstallAsync(
        TimeProvider? clock = null, ServerErrors? errors = null, Action<Dictionary<string, string?>>? configure = null)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            configure,
            replaceServices: services => services
                .AddLogging(logging => logging.AddProvider(errors ?? new ServerErrors()))
                .AddSingleton<IStartupFilter>(new AddressOfTheRequest())
                .AddSingleton(clock ?? TimeProvider.System)
                .Configure<KestrelServerOptions>(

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

    /// <summary>A clock on which a wait of one minute ends after one second.</summary>
    private sealed class FastMinute : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(1) : dueTime, period);
    }

    /// <summary>Keeps the errors that the server writes to its log.</summary>
    private sealed class ServerErrors : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        internal IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) =>
            categoryName.StartsWith("Microsoft.AspNetCore.Server.", StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _lines.Enqueue($"{formatter(state, exception)} {exception?.Message}");
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class Installation(HttpClient client, ControlCredentials key)
    {
        /// <summary>A public address, so that the network has its limits.</summary>
        private const string Address = "8.8.8.8";

        /// <summary>Sends only the start of a batch, and gives the answer, which has chunks.</summary>
        internal async Task<string> SendPartAsync(string batch, int sent)
        {
            using TcpClient phone = new();
            await phone.ConnectAsync(client.BaseAddress!.Host, client.BaseAddress.Port, Ct);
            await using NetworkStream connection = phone.GetStream();
            await connection.WriteAsync(
                Encoding.ASCII.GetBytes(
                    $"POST /v1/events HTTP/1.1\r\nHost: localhost\r\nX-Kyberware-Sdk-Key: {key.Token}\r\n{AddressOfTheRequest.Header}: {Address}\r\n"
                    + $"Content-Type: application/json\r\nContent-Length: {batch.Length}\r\n\r\n{batch[..sent]}"),
                Ct);
            using StreamReader reader = new(connection);
            char[] part = new char[4096];
            string answer = string.Empty;

            while (!answer.EndsWith("\r\n0\r\n\r\n", StringComparison.Ordinal) && await reader.ReadAsync(part, Ct) is > 0 and int read)
            {
                answer += new string(part, 0, read);
            }

            return answer;
        }

        /// <summary>Sends a body, and gives the status and the type of the problem.</summary>
        internal async Task<(HttpStatusCode Status, string? Problem)> SendAsync(string path, string body, bool isChunked = false)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri(path, UriKind.Relative));
            request.Headers.Add("X-Kyberware-Sdk-Key", key.Token);
            request.Headers.Add(AddressOfTheRequest.Header, Address);
            request.Headers.TransferEncodingChunked = isChunked;
            request.Headers.ExpectContinue = !isChunked;
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

            return (response.StatusCode, answer.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null);
        }
    }
}
