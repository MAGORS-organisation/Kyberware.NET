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

    internal static async Task<int> EnsureUpcomingAsync(
        NpgsqlConnection connection,
        int commandTimeoutSeconds,
        ILogger logger,
        CancellationToken ct)
    {
        int created = await connection.ExecuteScalarAsync<int>(
            new CommandDefinition(
                "SELECT kyberware_event_partitions_create()",
                commandTimeout: commandTimeoutSeconds,
                cancellationToken: ct));

        if (created > 0)
        {
            LogPartitionsCreated(logger, created, DaysAhead);
        }

        return created;
    }

    [LoggerMessage(
        EventId = 6305,
        Level = LogLevel.Information,
        Message = "Partition maintenance created {PartitionCount} event partition(s), keeping {DaysAhead} days ready.")]
    private static partial void LogPartitionsCreated(ILogger logger, int partitionCount, int daysAhead);
}
