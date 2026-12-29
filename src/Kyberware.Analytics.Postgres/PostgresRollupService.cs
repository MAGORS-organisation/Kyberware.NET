using System.Data.Common;

using Dapper;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Maintains the PostgreSQL rollup tables from the partitioned click stream.
/// </summary>
/// <remarks>
/// <para>
/// One pass does two things. It recomputes whole hourly buckets from raw events over a window that
/// starts a few hours before the previous watermark, then folds the complete days of that window
/// into the daily rollups and the attribution-quality rollup. Because buckets are recomputed and
/// overwritten rather than incremented, the overlap costs a little work and buys correctness in
/// the face of late arrivals, retries and crashes.
/// </para>
/// <para>
/// The watermark never covers the last few minutes: the click stream is written from a bounded
/// channel, so the most recent buckets are still filling. Freezing one of those into a rollup and
/// then serving it as complete is the failure mode this design exists to avoid.
/// </para>
/// <para>
/// The pass also marks each domain with the hour of its first click (<c>domains.first_click_at</c>). The mark and
/// the hourly watermark commit together, and retention drops raw events only up to that watermark, so a click event
/// never leaves before the pass that counts it has set the mark. An event names its link, but not its domain: when
/// the link is deleted before that pass, the click sets no mark.
/// </para>
/// </remarks>
public sealed partial class PostgresRollupService : IRollupService
{
    private const string ClickHourlyState = "click_rollup_hourly";
    private const string ClickDailyState = "click_rollup_daily";
    private const string InstallHourlyState = "install_rollup_hourly";
    private const string InstallDailyState = "install_rollup_daily";
    private const string AttributionQualityState = "attribution_quality_daily";
    private const string DomainFirstClickState = "domain_first_click";

    /// <summary>After a stop, a pass counts a complete window, and this can take longer than a report.</summary>
    private const int MinimumTimeoutSeconds = 600;

    private readonly IAnalyticsConnectionFactory _connections;
    private readonly IOptionsMonitor<AnalyticsOptions> _options;
    private readonly IOptionsMonitor<AnalyticsRetentionOptions> _retention;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostgresRollupService> _logger;
    private long _lastPartitionMaintenanceTicks;

    /// <summary>Creates the service.</summary>
    /// <param name="connections">Factory for analytics database connections.</param>
    /// <param name="options">Monitor over the analytics options.</param>
    /// <param name="retention">Monitor over the retention options, which say how old an event can be.</param>
    /// <param name="timeProvider">Clock. Never <see cref="DateTime.UtcNow"/>.</param>
    /// <param name="logger">Logger for the job's own audit trail.</param>
    public PostgresRollupService(
        IAnalyticsConnectionFactory connections,
        IOptionsMonitor<AnalyticsOptions> options,
        IOptionsMonitor<AnalyticsRetentionOptions> retention,
        TimeProvider timeProvider,
        ILogger<PostgresRollupService> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _connections = connections;
        _options = options;
        _retention = retention;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RollupRunResult> RunAsync(CancellationToken ct)
    {
        AnalyticsOptions options = _options.CurrentValue;
        DateTimeOffset startedAt = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection = await _connections.OpenAsync(ct);

        await EnsureUpcomingPartitionsPeriodicallyAsync(connection, startedAt, ct);

        DateTimeOffset hourlyTarget = TruncateHour(
            startedAt.AddMinutes(-options.RollupLagMinutes));

        IReadOnlyDictionary<string, DateTimeOffset> state = await ReadStateAsync(connection, ct);

        // Each pass aggregates at most RollupMaxWindowHours, and the next pass starts where this
        // one ended, less the overlap that catches late events. A job that has been down for longer
        // than one window therefore walks forward window by window until it is level, instead of
        // jumping to the newest window and marking everything behind it as covered — the covered
        // span has to stay contiguous, because a report inside it is answered from the rollup and a
        // span that was never aggregated answers with zeros rather than with the truth. A job that
        // never ran starts at the first raw event for the same reason: retention drops the events
        // behind the watermark, also those that no pass has read.
        //
        // A window is always longer than the part that the pass counts again, for the hours and for the days. Otherwise
        // each pass would end where the one before it ended.
        int windowHours = Math.Max(options.RollupMaxWindowHours, options.RollupOverlapHours + 1);
        DateTimeOffset previousHourly = Earliest(state, ClickHourlyState, InstallHourlyState);
        DateTimeOffset hourlyFrom = previousHourly == DateTimeOffset.MinValue
            ? await FirstWindowStartAsync(connection, hourlyTarget.AddHours(-windowHours), ct)
            : OverlapStart(
                previousHourly,
                options.RollupOverlapHours,
                TruncateDay(startedAt.AddDays(-_retention.CurrentValue.RawDays)));
        DateTimeOffset hourlyThrough = Earlier(
            hourlyFrom.AddHours(windowHours),
            hourlyTarget);

        if (hourlyThrough <= hourlyFrom)
        {
            LogRollupIdle(hourlyTarget);
            return RollupRunResult.Idle(startedAt);
        }

        // A release that sets no marks does not advance their watermark. After an upgrade from such a release it is
        // missing or old, and the marks then come from all the rollup rows since then, not only from those of this pass.
        DateTimeOffset marksFrom = state.TryGetValue(DomainFirstClickState, out DateTimeOffset markedThrough)
            ? Earlier(hourlyFrom, markedThrough.AddHours(-options.RollupOverlapHours))
            : DateTimeOffset.UnixEpoch;

        int dailyWindowDays = Math.Max(2, windowHours / 24);
        DateTimeOffset dailyTarget = TruncateDay(hourlyThrough);
        DateTimeOffset previousDaily =
            Earliest(state, ClickDailyState, InstallDailyState, AttributionQualityState);
        DateTimeOffset dailyFrom = previousDaily == DateTimeOffset.MinValue
            ? dailyTarget.AddDays(-dailyWindowDays)
            : TruncateDay(previousDaily.AddDays(-1));
        DateTimeOffset dailyThrough = Earlier(dailyFrom.AddDays(dailyWindowDays), dailyTarget);

        int clickHourly;
        int installHourly;
        int clickDaily = 0;
        int installDaily = 0;
        int quality = 0;

        await using (DbTransaction transaction = await connection.BeginTransactionAsync(ct))
        {
            clickHourly = await ExecuteWindowAsync(
                connection, transaction, AnalyticsSqlScripts.RefreshClickRollupHourly,
                hourlyFrom, hourlyThrough, startedAt, ct);

            installHourly = await ExecuteWindowAsync(
                connection, transaction, AnalyticsSqlScripts.RefreshInstallRollupHourly,
                hourlyFrom, hourlyThrough, startedAt, ct);

            await AdvanceAsync(
                connection, transaction, ClickHourlyState, hourlyFrom, hourlyThrough, startedAt, ct);
            await AdvanceAsync(
                connection, transaction, InstallHourlyState, hourlyFrom, hourlyThrough, startedAt, ct);

            if (dailyThrough > dailyFrom)
            {
                clickDaily = await ExecuteWindowAsync(
                    connection, transaction, AnalyticsSqlScripts.RefreshClickRollupDaily,
                    dailyFrom, dailyThrough, startedAt, ct);

                installDaily = await ExecuteWindowAsync(
                    connection, transaction, AnalyticsSqlScripts.RefreshInstallRollupDaily,
                    dailyFrom, dailyThrough, startedAt, ct);

                quality = await ExecuteWindowAsync(
                    connection, transaction, AnalyticsSqlScripts.RefreshAttributionQualityDaily,
                    dailyFrom, dailyThrough, startedAt, ct);

                await AdvanceAsync(
                    connection, transaction, ClickDailyState, dailyFrom, dailyThrough, startedAt, ct);
                await AdvanceAsync(
                    connection, transaction, InstallDailyState, dailyFrom, dailyThrough, startedAt, ct);
                await AdvanceAsync(
                    connection,
                    transaction,
                    AttributionQualityState,
                    dailyFrom,
                    dailyThrough,
                    startedAt,
                    ct);
            }

            // Last, because it locks the domains that it marks until the commit.
            _ = await ExecuteWindowAsync(
                connection, transaction, AnalyticsSqlScripts.MarkDomainFirstClicks,
                marksFrom, hourlyThrough, startedAt, ct);
            await AdvanceAsync(
                connection, transaction, DomainFirstClickState, marksFrom, hourlyThrough, startedAt, ct);

            await transaction.CommitAsync(ct);
        }

        DateTimeOffset finishedAt = _timeProvider.GetUtcNow();

        LogRollupCompleted(
            hourlyFrom,
            hourlyThrough,
            clickHourly + installHourly,
            dailyThrough,
            clickDaily + installDaily + quality);

        return new RollupRunResult
        {
            StartedAt = startedAt,
            FinishedAt = finishedAt,
            HourlyFrom = hourlyFrom,
            HourlyThrough = hourlyThrough,
            DailyFrom = dailyFrom,
            DailyThrough = dailyThrough,
            ClickRowsHourly = clickHourly,
            InstallRowsHourly = installHourly,
            ClickRowsDaily = clickDaily,
            InstallRowsDaily = installDaily,
            AttributionQualityRows = quality,
        };
    }

    private async Task EnsureUpcomingPartitionsPeriodicallyAsync(
        NpgsqlConnection connection,
        DateTimeOffset now,
        CancellationToken ct)
    {
        long nowTicks = now.UtcTicks;
        long previousTicks = Volatile.Read(ref _lastPartitionMaintenanceTicks);
        if (previousTicks != 0 && nowTicks - previousTicks < TimeSpan.TicksPerHour)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPartitionMaintenanceTicks, nowTicks, previousTicks) != previousTicks)
        {
            return;
        }

        await PostgresPartitionMaintenance.EnsureUpcomingAsync(
            connection,
            _connections.CommandTimeoutSeconds,
            _timeProvider,
            _logger,
            ct);
    }

    /// <summary>Truncates an instant down to the start of its UTC hour.</summary>
    /// <param name="value">The instant to truncate.</param>
    /// <returns>The start of the hour containing <paramref name="value"/>.</returns>
    internal static DateTimeOffset TruncateHour(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        return new DateTimeOffset(
            new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>Truncates an instant down to the start of its UTC day.</summary>
    /// <param name="value">The instant to truncate.</param>
    /// <returns>Midnight UTC of the day containing <paramref name="value"/>.</returns>
    internal static DateTimeOffset TruncateDay(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        return new DateTimeOffset(new DateTime(utc.Year, utc.Month, utc.Day, 0, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>Where the overlap of a pass starts: some hours before the watermark, but not on a day without its events.</summary>
    /// <remarks>
    /// Retention deletes the days that are older than <paramref name="rawCutoff"/> and behind the watermark. The overlap can
    /// reach into such a day when this job stood still for weeks. A second count would then find the installs, which stay, but
    /// not their conversions.
    /// </remarks>
    private static DateTimeOffset OverlapStart(DateTimeOffset watermark, int overlapHours, DateTimeOffset rawCutoff)
    {
        DateTimeOffset start = TruncateHour(watermark.AddHours(-overlapHours));
        DateTimeOffset firstDayWithEvents = Earlier(TruncateDay(watermark), rawCutoff);

        return start >= firstDayWithEvents ? start : firstDayWithEvents;
    }

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;

    /// <summary>
    /// The oldest watermark among the named rollups. A rollup that has never run has no row, and
    /// is treated as covering nothing — the caller then starts at the first raw event, and still
    /// reads one window with each pass, not the whole history in one transaction.
    /// </summary>
    private static DateTimeOffset Earliest(
        IReadOnlyDictionary<string, DateTimeOffset> state,
        params string[] names)
    {
        DateTimeOffset earliest = DateTimeOffset.MaxValue;

        foreach (string name in names)
        {
            DateTimeOffset value = state.TryGetValue(name, out DateTimeOffset covered)
                ? covered
                : DateTimeOffset.MinValue;

            if (value < earliest)
            {
                earliest = value;
            }
        }

        return earliest == DateTimeOffset.MaxValue ? DateTimeOffset.MinValue : earliest;
    }

    /// <summary>
    /// Where rollups that have never run start: one window before the target, or on the day of the first
    /// raw event when that is earlier.
    /// </summary>
    /// <remarks>
    /// Events are older than one window when the installation used the ClickHouse provider before, or when
    /// the worker was switched off. The start is a whole day, because the daily rollups read whole days.
    /// </remarks>
    private async Task<DateTimeOffset> FirstWindowStartAsync(
        NpgsqlConnection connection,
        DateTimeOffset latest,
        CancellationToken ct)
    {
        // The primary key of each partition begins with occurred_at: this reads one index entry of each.
        const string Sql = """
            SELECT least((SELECT min(occurred_at) FROM click_events),
                         (SELECT min(occurred_at) FROM sdk_events))
            """;

        DateTime? first = await connection.ExecuteScalarAsync<DateTime?>(
            new CommandDefinition(Sql, commandTimeout: _connections.CommandTimeoutSeconds, cancellationToken: ct));

        return first is { } instant
            ? Earlier(latest, TruncateDay(new DateTimeOffset(DateTime.SpecifyKind(instant, DateTimeKind.Utc))))
            : latest;
    }

    private static async Task<IReadOnlyDictionary<string, DateTimeOffset>> ReadStateAsync(
        NpgsqlConnection connection,
        CancellationToken ct)
    {
        const string Sql = """
            SELECT name AS "Name", covered_through AS "CoveredThrough"
            FROM analytics_rollup_state
            """;


        IEnumerable<RollupStateRow> rows = await connection.QueryAsync<RollupStateRow>(
            new CommandDefinition(Sql, cancellationToken: ct));

        Dictionary<string, DateTimeOffset> state = new(StringComparer.Ordinal);

        foreach (RollupStateRow row in rows)
        {
            state[row.Name] = new DateTimeOffset(
                DateTime.SpecifyKind(row.CoveredThrough, DateTimeKind.Utc));
        }

        return state;
    }

    private async Task<int> ExecuteWindowAsync(
        NpgsqlConnection connection,
        DbTransaction transaction,
        string scriptName,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset now,
        CancellationToken ct)
    {
        CommandDefinition command = new(
            AnalyticsSqlScripts.Read(scriptName),
            new
            {
                from = from.UtcDateTime,
                to = to.UtcDateTime,
                now = now.UtcDateTime,
            },
            transaction,
            commandTimeout: Math.Max(_connections.CommandTimeoutSeconds, MinimumTimeoutSeconds),
            cancellationToken: ct);

        return await connection.ExecuteAsync(command);
    }

    private async Task AdvanceAsync(
        NpgsqlConnection connection,
        DbTransaction transaction,
        string name,
        DateTimeOffset coveredFrom,
        DateTimeOffset coveredThrough,
        DateTimeOffset now,
        CancellationToken ct)
    {
        CommandDefinition command = new(
            AnalyticsSqlScripts.Read(AnalyticsSqlScripts.UpsertRollupState),
            new
            {
                name,
                coveredFrom = coveredFrom.UtcDateTime,
                coveredThrough = coveredThrough.UtcDateTime,
                now = now.UtcDateTime,
            },
            transaction,
            commandTimeout: _connections.CommandTimeoutSeconds,
            cancellationToken: ct);

        await connection.ExecuteAsync(command);
    }

    [LoggerMessage(
        EventId = 6200,
        Level = LogLevel.Debug,
        Message = "Analytics rollup found nothing to aggregate up to {HourlyTarget:o}.")]
    private partial void LogRollupIdle(DateTimeOffset hourlyTarget);

    [LoggerMessage(
        EventId = 6201,
        Level = LogLevel.Information,
        Message = "Analytics rollup aggregated {HourlyFrom:o}..{HourlyThrough:o} "
                  + "({HourlyRows} hourly rows) and days through {DailyThrough:o} "
                  + "({DailyRows} daily rows).")]
    private partial void LogRollupCompleted(
        DateTimeOffset hourlyFrom,
        DateTimeOffset hourlyThrough,
        int hourlyRows,
        DateTimeOffset dailyThrough,
        int dailyRows);
}
