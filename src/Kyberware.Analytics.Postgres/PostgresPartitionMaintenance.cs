using Dapper;

using Microsoft.Extensions.Logging;

using Npgsql;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Shared helper that creates future daily partitions for partitioned raw-event tables before
/// ingestion reaches midnight UTC.
/// </summary>
internal static partial class PostgresPartitionMaintenance
{
    /// <summary>For how many days the function creates partitions, for the log.</summary>
    internal const int DaysAhead = 7;

    /// <summary>A call can move all events of one day, and this can take longer than a report.</summary>
    private const int MinimumTimeoutSeconds = 600;

    /// <summary>For how long one run moves events of earlier days. The next run goes on.</summary>
    private static readonly TimeSpan WorkingTime = TimeSpan.FromMinutes(1);

    internal static async Task EnsureUpcomingAsync(
        NpgsqlConnection connection,
        int commandTimeoutSeconds,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken ct)
    {
        CommandDefinition command = new(
            "SELECT kyberware_event_partitions_create()",
            commandTimeout: Math.Max(commandTimeoutSeconds, MinimumTimeoutSeconds),
            cancellationToken: ct);
        long started = timeProvider.GetTimestamp();
        int created = 0;

        try
        {
            // Each call is a transaction of its own. The first one creates the next days. After it, each call moves the events
            // of one earlier day, for example after some weeks without this worker.
            int inCall;

            do
            {
                inCall = await connection.ExecuteScalarAsync<int>(command);
                created += inCall;
            }
            while (inCall > 0 && timeProvider.GetElapsedTime(started) < WorkingTime);
        }
        catch (PostgresException exception) when (IsLocked(exception))
        {
            // For example, a backup reads the tables. There are partitions for some days, so the next run is early enough.
            LogTablesLocked(logger, exception);
        }

        if (created > 0)
        {
            LogPartitionsCreated(logger, created, DaysAhead);
        }
    }

    /// <summary>Whether another transaction uses the event tables for too long.</summary>
    internal static bool IsLocked(PostgresException exception) =>
        exception.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected;

    [LoggerMessage(
        EventId = 6305,
        Level = LogLevel.Information,
        Message = "Partition maintenance created {PartitionCount} event partition(s), keeping {DaysAhead} days ready.")]
    private static partial void LogPartitionsCreated(ILogger logger, int partitionCount, int daysAhead);

    [LoggerMessage(
        EventId = 6307,
        Level = LogLevel.Warning,
        Message = "Partition maintenance waits for its next run, because another transaction uses the event tables, "
                  + "for example a backup.")]
    internal static partial void LogTablesLocked(ILogger logger, Exception exception);
}
