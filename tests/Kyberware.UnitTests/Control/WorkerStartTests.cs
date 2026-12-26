using System.Collections.Concurrent;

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
