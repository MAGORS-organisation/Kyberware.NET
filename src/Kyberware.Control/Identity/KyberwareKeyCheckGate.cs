using System.Threading.RateLimiting;

namespace Kyberware.Control.Identity;

/// <summary>
/// Limits how many Argon2id calculations for the check of a key run at the same time in this replica, for all networks together.
/// </summary>
/// <remarks>
/// <para>
/// A calculation needs about 19 MiB and one processor. <see cref="KyberwareAuthAttemptLimiter"/> counts for each network, so many
/// networks together could start any number of them, also with keys that nobody issued.
/// </para>
/// <para>
/// A known and an unknown prefix use the same places and the same queue, so the time of an answer does not tell which prefix
/// exists. A request that waits here holds no thread.
/// </para>
/// </remarks>
public sealed partial class KyberwareKeyCheckGate : IDisposable
{
    /// <summary>How many checks wait for a place at most.</summary>
    internal const int QueueLength = 100;

    /// <summary>Longest wait for a place. The Web SDK waits 4 seconds for an answer.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan BetweenWarnings = TimeSpan.FromMinutes(1);

    private readonly ConcurrencyLimiter _places;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<KyberwareKeyCheckGate> _logger;
    private readonly Lock _warning = new();
    private DateTimeOffset _nextWarning = DateTimeOffset.MinValue;

    /// <summary>Creates the gate for the processors that this process can use.</summary>
    /// <param name="timeProvider">Clock for the longest wait.</param>
    /// <param name="logger">Logger.</param>
    public KyberwareKeyCheckGate(TimeProvider timeProvider, ILogger<KyberwareKeyCheckGate> logger)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _timeProvider = timeProvider;
        _logger = logger;
        Places = PlacesFor(Environment.ProcessorCount);
        _places = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = Places,
            QueueLimit = QueueLength,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    /// <summary>How many calculations can run at the same time.</summary>
    internal int Places { get; }

    /// <summary>How many calculations run at this moment.</summary>
    internal int Running => Places - (int)_places.GetStatistics()!.CurrentAvailablePermits;

    /// <summary>How many checks wait for a place at this moment.</summary>
    internal int Waiting => (int)_places.GetStatistics()!.CurrentQueuedCount;

    /// <summary>The places for a number of processors: at least 2, so that one slow check does not stop all others, and at most 8,
    /// because of their memory.</summary>
    /// <param name="processors">The processors that the process can use.</param>
    /// <returns>The number of places.</returns>
    internal static int PlacesFor(int processors) => Math.Clamp(processors, 2, 8);

    /// <summary>Runs the calculation when a place is free.</summary>
    /// <param name="check">The check that needs the calculation.</param>
    /// <param name="calculation">Compares a key with a hash.</param>
    /// <returns>The result of the calculation, or <see langword="null"/> when it did not run.</returns>
    internal async Task<bool?> RunAsync(KeyCheck check, Func<bool> calculation)
    {
        using RateLimitLease? place = await TakePlaceAsync(check);

        return place is null ? null : calculation();
    }

    /// <inheritdoc />
    public void Dispose() => _places.Dispose();

    private async Task<RateLimitLease?> TakePlaceAsync(KeyCheck check)
    {
        // Also when all clients hung up: a free place costs nobody a wait, and the next request finds the key in memory.
        RateLimitLease place = _places.AttemptAcquire();

        if (place.IsAcquired)
        {
            return place;
        }

        place.Dispose();
        using CancellationTokenSource time = new(LongestWait, _timeProvider);
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(time.Token, check.Abandoned);
        check.IsInQueue = true;

        try
        {
            place = await _places.AcquireAsync(1, end.Token);

            if (place.IsAcquired)
            {
                return place;
            }

            place.Dispose();
        }
        catch (OperationCanceledException) when (check.Abandoned.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            // The longest wait is over.
        }
        finally
        {
            check.IsInQueue = false;
        }

        WarnSometimes();

        return null;
    }

    /// <summary>A flood fills the queue again and again, and the log must stay readable.</summary>
    private void WarnSometimes()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_warning)
        {
            if (now < _nextWarning)
            {
                return;
            }

            _nextWarning = now + BetweenWarnings;
        }

        LogFull(_logger, Places, Waiting);
    }

    [LoggerMessage(
        EventId = 5908,
        Level = LogLevel.Warning,
        Message = "This replica could not check a key in time, so the request got the status 429. All {Places} places for the check of "
            + "a key were in use, and {Waiting} checks wait now. The next warning comes after one minute at the earliest.")]
    private static partial void LogFull(ILogger logger, int places, int waiting);
}
