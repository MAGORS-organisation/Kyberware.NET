using Dapper;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Brings the analytics rollup schema up to date when the host starts: the rollup and quality
/// tables, the rollup state and retention run ledgers, and the <c>kyberware_platform_of</c> function the
/// breakdown queries group by.
/// </summary>
/// <remarks>
/// <para>
/// The schema lives in <c>Sql/001_analytics_rollups.sql</c>, outside the EF Core migration set on
/// purpose: the PostgreSQL analytics provider is one of two, and an operator who runs the
/// ClickHouse provider has no use for these tables. Every statement in the script is idempotent
/// (<c>IF NOT EXISTS</c>, <c>OR REPLACE</c>), so running it on every start costs one round trip and
/// changes nothing on a database that already has the schema.
/// </para>
/// <para>
/// A failure is logged and does not stop the host. The control plane still manages links, keys and
/// domains without the rollup schema; what it cannot do is aggregate, and the rollup and retention
/// workers say so on every run until the script is applied by a role that may create tables.
/// </para>
/// <para>
/// PostgreSQL does not have to answer when the host starts: with the Helm chart, the bundled PostgreSQL usually comes
/// later. Each new connection of the module therefore creates the schema when it is missing, so that no worker and no
/// report comes before it.
/// </para>
/// </remarks>
internal sealed partial class PostgresAnalyticsSchema : IHostedService
{
    private readonly IAnalyticsConnectionFactory _connections;
    private readonly ILogger<PostgresAnalyticsSchema> _logger;

    /// <summary>Creates the initializer.</summary>
    /// <param name="connections">Connections to the analytics database.</param>
    /// <param name="logger">Logger.</param>
    public PostgresAnalyticsSchema(
        IAnalyticsConnectionFactory connections,
        ILogger<PostgresAnalyticsSchema> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(logger);

        _connections = connections;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlConnection connection = await _connections.OpenAsync(cancellationToken);
            _ = await ApplyAsync(connection, _connections.CommandTimeoutSeconds, cancellationToken);

            LogSchemaReady();
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            LogSchemaFailed(exception, AnalyticsSqlScripts.Migration);
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            LogSchemaLater(exception.Message);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Creates the schema when it is missing.</summary>
    /// <param name="connection">A new connection to the analytics database.</param>
    /// <returns>A task that completes when the schema is there, or when the role may not create it.</returns>
    internal static async Task EnsureAsync(NpgsqlConnection connection)
    {
        // The last table of the script.
        if (await connection.ExecuteScalarAsync<bool>("SELECT to_regclass('analytics_retention_runs') IS NOT NULL"))
        {
            return;
        }

        try
        {
            _ = await ApplyAsync(connection, commandTimeoutSeconds: null, CancellationToken.None);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            // Most reports do not need the schema. A statement that needs it fails and says so.
        }
    }

    /// <summary>Runs the script. Every statement in it is idempotent.</summary>
    /// <remarks>
    /// Two sessions can come at the same time, for example of two replicas, and PostgreSQL refuses one of two that create
    /// the same table. All statements are one transaction, so the lock ends with the script.
    /// </remarks>
    private static Task<int> ApplyAsync(NpgsqlConnection connection, int? commandTimeoutSeconds, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(6500);\n" + AnalyticsSqlScripts.Read(AnalyticsSqlScripts.Migration),
            commandTimeout: commandTimeoutSeconds,
            cancellationToken: cancellationToken));

    [LoggerMessage(
        EventId = 6500,
        Level = LogLevel.Debug,
        Message = "The analytics rollup schema is in place.")]
    private partial void LogSchemaReady();

    [LoggerMessage(
        EventId = 6501,
        Level = LogLevel.Error,
        Message = "The analytics rollup schema could not be applied. Aggregation, retention and "
            + "breakdowns by platform stay unavailable until {Script} is run against the analytics "
            + "database by a role that may create tables.")]
    private partial void LogSchemaFailed(Exception exception, string script);

    [LoggerMessage(
        EventId = 6502,
        Level = LogLevel.Warning,
        Message = "The analytics rollup schema could not be applied at the start: {Reason}. If it is missing, the next "
            + "connection to the analytics database creates it.")]
    private partial void LogSchemaLater(string reason);
}
