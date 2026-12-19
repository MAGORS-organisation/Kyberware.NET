using System.Diagnostics.CodeAnalysis;

using Dapper;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Enforces the analytics retention policy against PostgreSQL.
/// </summary>
/// <remarks>
/// <para>
/// The pass does three things, in this order. It detaches and drops every partition of the raw
/// event tables whose entire range is older than the raw window. It optionally clears
/// <c>ip_prefix</c> from the events still inside that window, leaving them hash-only. And it
/// deletes rollup rows older than the aggregate window. Then it writes what it did to
/// <c>analytics_retention_runs</c> — including when the run failed, because a retention job whose
/// failures leave no trace is not a control anybody can rely on.
/// </para>
/// <para>
/// Partitions are removed one statement at a time rather than in one transaction: <c>DETACH</c>
/// takes an ACCESS EXCLUSIVE lock on the parent, and holding one across thirty partitions would
/// stall the click stream writers for as long as the whole pass takes. An interrupted pass simply
/// removes fewer partitions and the next one finishes the job.
/// </para>
/// <para>
/// A dry run reports the partitions it would drop and removes nothing at all — it does not count
/// the rows it would anonymise or delete, because obtaining those counts means the same full scans
/// the real pass performs, and a dry run should be cheap enough to leave on.
/// </para>
/// </remarks>
public sealed partial class PostgresRetentionService : IRetentionService
{
    /// <summary>
    /// Partitioned raw event tables this policy governs. A table that is not partitioned simply
    /// returns no partitions and is skipped.
    /// </summary>
    private static readonly string[] PartitionedTables = ["click_events", "sdk_events"];

    private readonly IAnalyticsConnectionFactory _connections;
    private readonly IOptionsMonitor<AnalyticsRetentionOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostgresRetentionService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="connections">Factory for analytics database connections.</param>
    /// <param name="options">Monitor over the retention options.</param>
    /// <param name="timeProvider">Clock. Never <see cref="DateTime.UtcNow"/>.</param>
    /// <param name="logger">Logger for the job's own audit trail.</param>
    public PostgresRetentionService(
        IAnalyticsConnectionFactory connections,
        IOptionsMonitor<AnalyticsRetentionOptions> options,
        TimeProvider timeProvider,
        ILogger<PostgresRetentionService> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _connections = connections;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification =
            "The retention job's own execution has to be auditable, which includes the "
            + "runs that fail: the audit row has to be written whatever went wrong. The exception "
            + "is logged and rethrown, so nothing is swallowed and the caller still fails.")]
    public async Task<RetentionRunResult> RunAsync(CancellationToken ct)
    {
        AnalyticsRetentionOptions options = _options.CurrentValue;
        DateTimeOffset startedAt = _timeProvider.GetUtcNow();
        Guid runId = Guid.CreateVersion7(startedAt);
        List<string> dropped = [];
        long anonymised = 0;
        long rollupRowsDeleted = 0;

        await using NpgsqlConnection connection = await _connections.OpenAsync(ct);

        try
        {
            // Reading the watermark first is deliberate. It fails before anything has been
            // dropped when the analytics schema is missing — the state the start-up applier leaves
            // behind when it cannot create its tables (event 6501) — so a run that could not be
            // recorded in analytics_retention_runs has not deleted anything either. It also gives
            // the second guard below the instant up to which the raw events have been aggregated.
            DateTimeOffset aggregatedThrough = await ReadHourlyWatermarkAsync(connection, ct);
            DateTimeOffset requestedCutoff = TruncateDay(startedAt.AddDays(-options.RawDays));

            // Raw events are the only copy of anything the rollups have not aggregated yet, so the
            // cutoff never passes the watermark: a rollup job that is behind (or has never run)
            // holds the drop back rather than taking the data with it.
            DateTimeOffset rawCutoff = Earlier(requestedCutoff, aggregatedThrough);

            if (rawCutoff < requestedCutoff)
            {
                LogRawDropHeldBack(requestedCutoff, aggregatedThrough);
            }

            foreach (string parent in PartitionedTables)
            {
                await DropExpiredPartitionsAsync(
                    connection, parent, rawCutoff, options, dropped, ct);
            }

            // Always maintain upcoming partitions before any retention action: even in dry-run mode,
            // creating future daily partitions is non-destructive and keeps ingestion from failing.
            await PostgresPartitionMaintenance.EnsureUpcomingAsync(
                connection,
                _connections.CommandTimeoutSeconds,
                _logger,
                ct);

            if (options.IpPrefixDays is { } prefixDays && !options.DryRun)
            {
                anonymised = await ExecuteWithCutoffAsync(
                    connection,
                    AnalyticsSqlScripts.AnonymiseIpPrefix,
                    startedAt.AddDays(-prefixDays),
                    ct);
            }

            if (!options.DryRun)
            {
                rollupRowsDeleted = await ExecuteWithCutoffAsync(
                    connection,
                    AnalyticsSqlScripts.PruneRollups,
                    TruncateDay(startedAt.AddDays(-options.AggregatedDays)),
                    ct);
            }

            RetentionRunResult result = new()
            {
                Id = runId,
                StartedAt = startedAt,
                FinishedAt = _timeProvider.GetUtcNow(),
                RawDays = options.RawDays,
                AggregatedDays = options.AggregatedDays,
                IpPrefixDays = options.IpPrefixDays,
                DryRun = options.DryRun,
                PartitionsDropped = dropped,
                RowsAnonymised = anonymised,
                RollupRowsDeleted = rollupRowsDeleted,
                Status = options.DryRun
                    ? RetentionRunResult.StatusDryRun
                    : RetentionRunResult.StatusOk,
            };

            await RecordAsync(connection, result, ct);

            LogRetentionCompleted(
                result.Status,
                rawCutoff,
                dropped.Count,
                dropped.Count == 0 ? "(none)" : string.Join(", ", dropped),
                anonymised,
                rollupRowsDeleted);

            return result;
        }
        catch (Exception ex)
        {
            RetentionRunResult failure = new()
            {
                Id = runId,
                StartedAt = startedAt,
                FinishedAt = _timeProvider.GetUtcNow(),
                RawDays = options.RawDays,
                AggregatedDays = options.AggregatedDays,
                IpPrefixDays = options.IpPrefixDays,
                DryRun = options.DryRun,
                PartitionsDropped = dropped,
                RowsAnonymised = anonymised,
                RollupRowsDeleted = rollupRowsDeleted,
                Status = RetentionRunResult.StatusFailed,
                Error = ex.Message,
            };

            LogRetentionFailed(ex, dropped.Count);
            await TryRecordFailureAsync(connection, failure, ct);

            throw;
        }
    }

    /// <summary>
    /// Whether a relation name coming out of the system catalogue is safe to place in a DDL
    /// statement.
    /// </summary>
    /// <param name="identifier">The candidate name.</param>
    /// <returns><see langword="true"/> for a non-empty name of at most 63 characters made only of
    /// ASCII letters, digits and underscores.</returns>
    /// <remarks>
    /// The names already come from <c>pg_class</c> rather than from a caller, so this is the second
    /// lock on the door rather than the first. It exists because <c>ALTER TABLE … DETACH
    /// PARTITION</c> cannot take the partition name as a bound parameter, and a rule that says
    /// "this string is trusted because of where it came from" is exactly the rule that stops being
    /// true after a refactor.
    /// </remarks>
    internal static bool IsSafeIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Length > 63)
        {
            return false;
        }

        foreach (char c in identifier)
        {
            bool ok = c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static DateTimeOffset TruncateDay(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        return new DateTimeOffset(
            new DateTime(utc.Year, utc.Month, utc.Day, 0, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>
    /// The instant up to which both hourly rollups have aggregated the raw events.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// The earlier of the two watermarks, or <see cref="DateTimeOffset.MinValue"/> when either
    /// rollup has never run, which holds every drop back until it has.
    /// </returns>
    private async Task<DateTimeOffset> ReadHourlyWatermarkAsync(
        NpgsqlConnection connection,
        CancellationToken ct)
    {
        const string Sql = """
            SELECT covered_through
            FROM analytics_rollup_state
            WHERE name = ANY(ARRAY['click_rollup_hourly', 'install_rollup_hourly'])
            """;

        IEnumerable<DateTime> watermarks = await connection.QueryAsync<DateTime>(
            new CommandDefinition(
                Sql,
                commandTimeout: _connections.CommandTimeoutSeconds,
                cancellationToken: ct));

        List<DateTime> found = [.. watermarks];

        if (found.Count < 2)
        {
            return DateTimeOffset.MinValue;
        }

        return new DateTimeOffset(DateTime.SpecifyKind(found.Min(), DateTimeKind.Utc));
    }

    /// <summary>The earlier of two instants.</summary>
    /// <param name="left">One instant.</param>
    /// <param name="right">The other.</param>
    /// <returns>The earlier one.</returns>
    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;

    private async Task DropExpiredPartitionsAsync(
        NpgsqlConnection connection,
        string parent,
        DateTimeOffset cutoff,
        AnalyticsRetentionOptions options,
        List<string> dropped,
        CancellationToken ct)
    {
        IEnumerable<PartitionRow> partitions = await connection.QueryAsync<PartitionRow>(
            new CommandDefinition(
                AnalyticsSqlScripts.Read(AnalyticsSqlScripts.ListPartitions),
                new { parentTable = parent },
                commandTimeout: _connections.CommandTimeoutSeconds,
                cancellationToken: ct));

        foreach (PartitionRow partition in partitions)
        {
            if (dropped.Count >= options.MaxPartitionsPerRun)
            {
                return;
            }

            if (partition.UpperBound is not { } upper)
            {
                continue;
            }

            DateTimeOffset upperUtc = new(DateTime.SpecifyKind(upper, DateTimeKind.Utc));

            if (upperUtc > cutoff)
            {
                continue;
            }

            if (!IsSafeIdentifier(partition.PartitionName))
            {
                LogPartitionSkipped(partition.PartitionName);
                continue;
            }

            if (!options.DryRun)
            {
                await DetachAndDropAsync(connection, parent, partition.PartitionName, ct);
            }

            dropped.Add(partition.PartitionName);
            LogPartitionRemoved(partition.PartitionName, parent, upperUtc, options.DryRun);
        }
    }

    private async Task DetachAndDropAsync(
        NpgsqlConnection connection,
        string parent,
        string partition,
        CancellationToken ct)
    {
        string detach = $"ALTER TABLE \"{parent}\" DETACH PARTITION \"{partition}\"";
        string drop = $"DROP TABLE IF EXISTS \"{partition}\"";

        await connection.ExecuteAsync(new CommandDefinition(
            detach, commandTimeout: _connections.CommandTimeoutSeconds, cancellationToken: ct));

        await connection.ExecuteAsync(new CommandDefinition(
            drop, commandTimeout: _connections.CommandTimeoutSeconds, cancellationToken: ct));
    }

    private async Task<long> ExecuteWithCutoffAsync(
        NpgsqlConnection connection,
        string scriptName,
        DateTimeOffset cutoff,
        CancellationToken ct)
    {
        int affected = await connection.ExecuteAsync(new CommandDefinition(
            AnalyticsSqlScripts.Read(scriptName),
            new { cutoff = cutoff.UtcDateTime },
            commandTimeout: _connections.CommandTimeoutSeconds,
            cancellationToken: ct));

        return affected;
    }

    private async Task RecordAsync(
        NpgsqlConnection connection,
        RetentionRunResult result,
        CancellationToken ct)
    {
        await connection.ExecuteAsync(new CommandDefinition(
            AnalyticsSqlScripts.Read(AnalyticsSqlScripts.RecordRetentionRun),
            new
            {
                id = result.Id,
                startedAt = result.StartedAt.UtcDateTime,
                finishedAt = result.FinishedAt.UtcDateTime,
                rawDays = result.RawDays,
                aggregatedDays = result.AggregatedDays,
                ipPrefixDays = result.IpPrefixDays,
                dryRun = result.DryRun,
                partitionsDropped = result.PartitionsDropped.ToArray(),
                rowsAnonymised = result.RowsAnonymised,
                rollupRowsDeleted = result.RollupRowsDeleted,
                status = result.Status,
                error = result.Error,
            },
            commandTimeout: _connections.CommandTimeoutSeconds,
            cancellationToken: ct));
    }

    /// <summary>
    /// Writes the audit row for a failed run. A failure to record the failure must not replace the
    /// original exception, which is the one that explains what actually went wrong.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification =
            "This runs inside the failure path of RunAsync. If auditing the failure also fails "
            + "there is nothing left to do but log it; letting it propagate would replace the "
            + "original exception with a less informative one.")]
    private async Task TryRecordFailureAsync(
        NpgsqlConnection connection,
        RetentionRunResult failure,
        CancellationToken ct)
    {
        try
        {
            await RecordAsync(connection, failure, ct);
        }
        catch (Exception ex)
        {
            LogRetentionAuditFailed(ex);
        }
    }

    [LoggerMessage(
        EventId = 6300,
        Level = LogLevel.Information,
        Message = "Retention {Status}: cutoff {RawCutoff:o}, {PartitionCount} partitions removed "
                  + "[{Partitions}], {RowsAnonymised} events reduced to hash only, "
                  + "{RollupRowsDeleted} aggregate rows deleted.")]
    private partial void LogRetentionCompleted(
        string status,
        DateTimeOffset rawCutoff,
        int partitionCount,
        string partitions,
        long rowsAnonymised,
        long rollupRowsDeleted);

    [LoggerMessage(
        EventId = 6301,
        Level = LogLevel.Information,
        Message = "Retention removed partition {Partition} of {ParentTable} "
                  + "(upper bound {UpperBound:o}, dry run {DryRun}).")]
    private partial void LogPartitionRemoved(
        string partition,
        string parentTable,
        DateTimeOffset upperBound,
        bool dryRun);

    [LoggerMessage(
        EventId = 6302,
        Level = LogLevel.Warning,
        Message = "Retention refused to touch partition {Partition}: the relation name is not a "
                  + "plain identifier.")]
    private partial void LogPartitionSkipped(string partition);

    [LoggerMessage(
        EventId = 6303,
        Level = LogLevel.Error,
        Message = "Retention failed after removing {PartitionCount} partitions.")]
    private partial void LogRetentionFailed(Exception exception, int partitionCount);

    [LoggerMessage(
        EventId = 6304,
        Level = LogLevel.Error,
        Message = "Retention could not write its own audit row.")]
    private partial void LogRetentionAuditFailed(Exception exception);

    // Keep only raw-drop held-back warning; partition maintenance moved to PostgresPartitionMaintenance.

    [LoggerMessage(
        EventId = 6306,
        Level = LogLevel.Warning,
        Message = "Retention held the raw drop back at {AggregatedThrough:o} instead of "
                  + "{RequestedCutoff:o}: the hourly rollups have not aggregated that far yet, and "
                  + "raw events are the only copy of what they have not read.")]
    private partial void LogRawDropHeldBack(
        DateTimeOffset requestedCutoff,
        DateTimeOffset aggregatedThrough);

}
