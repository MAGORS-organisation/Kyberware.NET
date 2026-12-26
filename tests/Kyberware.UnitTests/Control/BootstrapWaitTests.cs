using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Bootstrap;
using Kyberware.Control.Identity;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;

using NSubstitute;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// When the bootstrap tries again, and what the operator reads until then. The database is only an error here. The
/// integration tests start the control plane before the migration and sign in after it.
/// </summary>
public sealed class BootstrapWaitTests
{
    private static readonly PostgresException NoTables = Refusal(PostgresErrorCodes.UndefinedTable, "relation \"tenants\" does not exist");

    private static readonly NpgsqlException NoAnswer = new(
        "Failed to connect to 10.96.0.12:5432",
        new SocketException((int)SocketError.ConnectionRefused));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutTables_TheStartUpDoesNotWait_AndTheTriesGoOnWithoutAnEnd()
    {
        using Subject subject = new(static _ => NoTables);

        // Nobody moves the clock, so a wait in the start-up would not end.
        await subject.StartAsync();
        Assert.Equal(1, subject.Tries);

        int[] seconds = await subject.Clock.EndWaitsAsync(8);
        Assert.Equal([1, 2, 4, 8, 16, 30, 30, 30], seconds);
        await subject.Clock.WaitedForAsync();
        Assert.Equal(9, subject.Tries);
    }

    [Fact]
    public async Task WhilePostgreSqlDoesNotAnswer_TheStartUpTriesFourTimes_AndThenTheTriesGoOn()
    {
        using Subject subject = new(static _ => NoAnswer);
        Task start = subject.StartAsync();

        int[] inTheStartUp = await subject.Clock.EndWaitsAsync(3);
        await start;
        Assert.Equal([1, 3, 6], inTheStartUp);
        Assert.Equal(4, subject.Tries);

        int[] later = await subject.Clock.EndWaitsAsync(3);
        Assert.Equal([1, 2, 4], later);
        await subject.Clock.WaitedForAsync();
        Assert.Equal(7, subject.Tries);
    }

    [Fact]
    public async Task TheOperatorReadsOnce_ThatTheControlPlaneWaits_AndThenEveryFiveMinutes()
    {
        using Subject subject = new(static _ => NoTables);
        await subject.StartAsync();

        (LogLevel level, string waits) = Assert.Single(subject.Log);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("waits for the database", waits, StringComparison.Ordinal);
        Assert.Contains("relation \"tenants\" does not exist", waits, StringComparison.Ordinal);
        Assert.Contains("tries again by itself", waits, StringComparison.Ordinal);

        // 31 seconds until the longest wait, and then 32 waits of 30 seconds: more than 16 minutes.
        _ = await subject.Clock.EndWaitsAsync(5 + 32);
        await subject.Clock.WaitedForAsync();

        string[] reminders = [.. subject.Log.Skip(1).Select(static line => line.Text)];
        Assert.Equal(3, reminders.Length);
        Assert.Contains("still waits for the database after 00:05:01", reminders[0], StringComparison.Ordinal);
        Assert.Contains("still waits for the database after 00:10:01", reminders[1], StringComparison.Ordinal);
        Assert.Contains("still waits for the database after 00:15:01", reminders[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AnErrorThatANewTryCannotSolve_EndsTheTries_InTheStartUpAndLater(int attempt)
    {
        using Subject subject = new(n => n == attempt ? new InvalidOperationException("No such service.") : NoTables);
        await subject.StartAsync();
        _ = await subject.Clock.EndWaitsAsync(attempt - 1);
        await (subject.Service.ExecuteTask ?? Task.CompletedTask).WaitAsync(StepClock.Patience, Ct);

        Assert.Equal(attempt, subject.Tries);
        Assert.Equal(LogLevel.Error, subject.Log.Last().Level);
        Assert.Equal(attempt, subject.Log.Count);
    }

    [Fact]
    public async Task AHostThatStops_EndsTheWait_AndNobodyReadsAnError()
    {
        using Subject subject = new(static _ => NoTables);
        await subject.StartAsync();
        await subject.Clock.WaitedForAsync();

        await subject.StopAsync();

        Assert.True(subject.Service.ExecuteTask?.IsCompletedSuccessfully);
        Assert.Equal(1, subject.Tries);
        Assert.Equal(LogLevel.Warning, Assert.Single(subject.Log).Level);
    }

    [Fact]
    public async Task ATryThatFailsBecauseTheHostStops_IsNotAnError()
    {
        TaskCompletionSource trying = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim stopping = new();
        using Subject subject = new(attempt =>
        {
            if (attempt == 1)
            {
                return NoTables;
            }

            trying.SetResult();
            stopping.Wait(Ct);
            return new ObjectDisposedException("the connection pool");
        });

        await subject.StartAsync();
        Task ended = Task.Run(() => subject.Clock.EndWaitsAsync(1), Ct);
        await trying.Task.WaitAsync(StepClock.Patience, Ct);
        Task stop = subject.StopAsync();
        stopping.Set();
        await Task.WhenAll(stop, ended);

        Assert.True(subject.Service.ExecuteTask?.IsCompletedSuccessfully);
        Assert.Equal(2, subject.Tries);
        Assert.Equal(LogLevel.Warning, Assert.Single(subject.Log).Level);
    }

    /// <summary>The server, the migration or an administrator changes these without the control plane.</summary>
    [Theory]
    [InlineData(PostgresErrorCodes.UndefinedTable)]
    [InlineData(PostgresErrorCodes.UndefinedColumn)]
    [InlineData(PostgresErrorCodes.InvalidCatalogName)]
    [InlineData(PostgresErrorCodes.InsufficientPrivilege)]
    [InlineData(PostgresErrorCodes.InvalidPassword)]
    [InlineData(PostgresErrorCodes.CannotConnectNow)]
    [InlineData(PostgresErrorCodes.ReadOnlySqlTransaction)]
    public void ARefusalThatCanEnd_IsAnObstacle(string sqlState)
    {
        PostgresException refusal = Refusal(sqlState, "not now");

        Assert.Same(refusal, ControlBootstrapService.FindObstacle(refusal));
        Assert.Same(refusal, ControlBootstrapService.FindObstacle(new DbUpdateException("Could not save.", refusal)));
    }

    [Fact]
    public void AConnectionThatFails_IsAnObstacle_AlsoAfterTheTriesOfEfCore()
    {
        TimeoutException late = new();

        Assert.Same(NoAnswer, ControlBootstrapService.FindObstacle(NoAnswer));
        Assert.Same(
            NoAnswer,
            ControlBootstrapService.FindObstacle(
                new RetryLimitExceededException("Three tries.", new DbUpdateException("Could not save.", NoAnswer))));
        Assert.Same(late, ControlBootstrapService.FindObstacle(late));
    }

    /// <summary>The values of the first tenant come from the configuration, and they do not change until the next start.</summary>
    [Theory]
    [InlineData(PostgresErrorCodes.StringDataRightTruncation)]
    [InlineData(PostgresErrorCodes.CharacterNotInRepertoire)]
    [InlineData(PostgresErrorCodes.CheckViolation)]
    public void AValueThatPostgreSqlRefuses_IsNotAnObstacle(string sqlState) =>
        Assert.Null(ControlBootstrapService.FindObstacle(
            new DbUpdateException("Could not save.", Refusal(sqlState, "not this value"))));

    [Fact]
    public void AnErrorThatDoesNotComeFromTheDatabase_IsNotAnObstacle() =>
        Assert.Null(ControlBootstrapService.FindObstacle(new InvalidOperationException("outer", new ArgumentException("inner"))));

    private static PostgresException Refusal(string sqlState, string text) => new(text, "ERROR", "ERROR", sqlState);

    /// <summary>The service over a database that answers each try with an error.</summary>
    private sealed class Subject : IServiceScopeFactory, ILogger<ControlBootstrapService>, IDisposable
    {
        private readonly Func<int, Exception> _error;
        private int _tries;

        internal Subject(Func<int, Exception> error)
        {
            _error = error;

            IOptionsMonitor<BootstrapOptions> bootstrap = Substitute.For<IOptionsMonitor<BootstrapOptions>>();
            bootstrap.CurrentValue.Returns(new BootstrapOptions());
            IOptionsMonitor<KyberwareControlOptions> control = Substitute.For<IOptionsMonitor<KyberwareControlOptions>>();
            control.CurrentValue.Returns(new KyberwareControlOptions());

            Service = new ControlBootstrapService(
                this, bootstrap, control, new KyberwareInstanceOperator(control), Clock, this, TextWriter.Null);
        }

        internal ControlBootstrapService Service { get; }

        internal StepClock Clock { get; } = new();

        internal ConcurrentQueue<(LogLevel Level, string Text)> Log { get; } = new();

        internal int Tries => Volatile.Read(ref _tries);

        internal Task StartAsync() => Service.StartAsync(Ct).WaitAsync(StepClock.Patience, Ct);

        internal Task StopAsync() => Service.StopAsync(Ct).WaitAsync(StepClock.Patience, Ct);

        public IServiceScope CreateScope() => throw _error(Interlocked.Increment(ref _tries));

        public void Dispose() => Service.Dispose();

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Log.Enqueue((logLevel, formatter(state, exception)));
    }

    /// <summary>A clock that stands still. A wait on it ends when the test says so.</summary>
    private sealed class StepClock : TimeProvider
    {
        /// <summary>How long a test waits for the service, so that an error in it does not hold the whole run.</summary>
        internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        private readonly Channel<Wait> _waits = Channel.CreateUnbounded<Wait>();
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Wait wait = new(dueTime, () => callback(state));
            _ = _waits.Writer.TryWrite(wait);
            return wait;
        }

        /// <summary>Completes when the service waits again.</summary>
        internal async Task WaitedForAsync() => _ = await _waits.Reader.WaitToReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);

        /// <summary>Ends the next waits, and says how many seconds each of them had.</summary>
        internal async Task<int[]> EndWaitsAsync(int count)
        {
            int[] seconds = new int[count];

            for (int i = 0; i < count; i++)
            {
                Wait wait = await _waits.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);
                seconds[i] = (int)wait.Length.TotalSeconds;
                _ = Interlocked.Add(ref _now, wait.Length.Ticks);
                wait.End();
            }

            return seconds;
        }
    }

    private sealed record Wait(TimeSpan Length, Action End) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
