using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

using Kyberware.Control.Workers;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The first pass of a worker waits for the database. The bootstrap tests of the integration suite have the other half:
/// the pass that comes after the migration.
/// </summary>
public sealed class WorkerStartTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(6 * 60 * 60, new[] { 1, 2, 4, 8, 16, 30, 30 })]
    [InlineData(5, new[] { 1, 2, 4, 5, 5 })]
    public async Task WhilePostgreSqlDoesNotAnswer_TheFirstPassWaits_AndTheOperatorReadsItOnce(int interval, int[] expected)
    {
        await using Subject subject = new(TimeSpan.FromSeconds(interval));
        await subject.Worker.StartAsync(Ct);

        Assert.Equal(expected, await subject.Clock.EndWaitsAsync(expected.Length));
        await subject.Clock.WaitedForAsync();

        Assert.Equal(0, subject.Worker.Passes);
        string line = Assert.Single(subject.Log, static text => !text.Contains("started with an interval", StringComparison.Ordinal));
        Assert.Contains("Its first pass comes when PostgreSQL answers", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHostThatStops_EndsTheWait_WithoutAPass()
    {
        await using Subject subject = new(TimeSpan.FromHours(1));
        await subject.Worker.StartAsync(Ct);
        await subject.Clock.WaitedForAsync();

        await subject.Worker.StopAsync(Ct).WaitAsync(StepClock.Patience, Ct);

        Assert.True(subject.Worker.ExecuteTask?.IsCompletedSuccessfully);
        Assert.Equal(0, subject.Worker.Passes);
    }

    /// <summary>
    /// For example PgBouncer without its PostgreSQL. While the first connection of a pool reads the types of the database, Npgsql
    /// lets the other ones wait, and then they get a plain TimeoutException. Out of a worker, it would stop the host.
    /// </summary>
    [Fact]
    public async Task AServerThatSignsInAndThenSaysNothing_IsNotReady_AndMakesNobodyTheLeader()
    {
        using TcpListener server = new(IPAddress.Loopback, port: 0);
        server.Start();
        Task clients = SignInAsync(server);

        await using (NpgsqlDataSource database = NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port={((IPEndPoint)server.LocalEndpoint).Port};Username=kyberware;SSL Mode=Disable;GSS Encryption Mode=Disable;Timeout=1"))
        {
            PostgresLeaderLock leader = new(database, NullLogger<PostgresLeaderLock>.Instance);

            // One of the six reads the types until its time is over, and the other ones wait for it.
            Task<bool>[] ready = [.. Enumerable.Range(0, 3).Select(_ => leader.DatabaseIsReadyAsync(StepClock.Patience, Ct))];
            Task<LeaderLease?>[] leases =
                [.. Enumerable.Range(0, 3).Select(_ => leader.TryAcquireAsync("kyberware.worker.test", StepClock.Patience, Ct))];

            Assert.All(await Task.WhenAll(ready), Assert.False);
            Assert.All(await Task.WhenAll(leases), Assert.Null);
        }

        server.Stop();
        await clients;
    }

    /// <summary>Accepts each client as PostgreSQL does, and then never answers.</summary>
    private static async Task SignInAsync(TcpListener server)
    {
        List<TcpClient> clients = [];

        try
        {
            while (true)
            {
                TcpClient client = await server.AcceptTcpClientAsync(Ct);
                clients.Add(client);

                // AuthenticationOk, the version of the server, and ReadyForQuery.
                await client.GetStream().WriteAsync(
                    "R\0\0\0\b\0\0\0\0S\0\0\0\u0018server_version\019.0\0Z\0\0\0\u0005I"u8.ToArray(), Ct);
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException or IOException)
        {
            // The test has stopped the server, or a client has gone.
        }
        finally
        {
            clients.ForEach(static client => client.Dispose());
        }
    }

    /// <summary>A worker over a PostgreSQL that is not there. The path of a socket fails at once on each system.</summary>
    private sealed class Subject : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _database = NpgsqlDataSource.Create("Host=/kyberware-no-such-directory");
        private readonly WorkerMetrics _metrics = new(meterFactory: null);

        internal Subject(TimeSpan interval) =>
            Worker = new CountingWorker(
                new PostgresLeaderLock(_database, NullLogger<PostgresLeaderLock>.Instance), _metrics, Clock, Log, interval);

        internal StepClock Clock { get; } = new();

        internal ConcurrentQueue<string> Log { get; } = new();

        internal CountingWorker Worker { get; }

        public async ValueTask DisposeAsync()
        {
            await Worker.StopAsync(CancellationToken.None);
            Worker.Dispose();
            _metrics.Dispose();
            await _database.DisposeAsync();
        }
    }

    private sealed class CountingWorker(
        PostgresLeaderLock leader,
        WorkerMetrics metrics,
        TimeProvider clock,
        ConcurrentQueue<string> log,
        TimeSpan interval) : LeaderElectedBackgroundService(leader, metrics, clock, new Lines(log))
    {
        private int _passes;

        internal int Passes => Volatile.Read(ref _passes);

        protected override string JobName => "kyberware.worker.test";

        protected override bool IsEnabled => true;

        protected override TimeSpan Interval => interval;

        protected override bool RunAtStartup => true;

        protected override TimeSpan LockTimeout => StepClock.Patience;

        protected override TimeSpan StartupJitter => TimeSpan.Zero;

        protected override Task<string> RunPassAsync(CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _passes);
            return Task.FromResult("done");
        }
    }

    private sealed class Lines(ConcurrentQueue<string> log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => log.Enqueue(formatter(state, exception));
    }
}
