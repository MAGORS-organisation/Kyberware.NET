using System.Globalization;

using Npgsql;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// Makes the database refuse every outbox row of one webhook subscription until disposed.
/// </summary>
/// <remarks>
/// A refused <c>webhook_deliveries</c> insert stands in for a crash between a state change and its
/// announcement. Code that writes both in one transaction rolls the state change back; code that
/// announces after the commit leaves the state changed and the tenant uninformed. The trigger
/// matches one subscription only, so tests that share the database are not affected.
/// </remarks>
public sealed class OutboxRefusal : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly string _name;

    private OutboxRefusal(NpgsqlDataSource dataSource, string name)
    {
        _dataSource = dataSource;
        _name = name;
    }

    /// <summary>Starts refusing the outbox rows of a subscription.</summary>
    /// <param name="dataSource">The test database.</param>
    /// <param name="subscriptionId">The subscription whose rows are refused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle that stops the refusal when disposed.</returns>
    public static async Task<OutboxRefusal> BeginAsync(
        NpgsqlDataSource dataSource,
        Guid subscriptionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        string name = "kyb_test_refuse_" + subscriptionId.ToString("N", CultureInfo.InvariantCulture);

        _ = await Sql.ExecuteAsync(
            dataSource,
            "CREATE FUNCTION " + name + "() RETURNS trigger LANGUAGE plpgsql AS "
                + "$fn$ BEGIN RAISE EXCEPTION 'outbox row refused by the test'; END $fn$",
            cancellationToken: cancellationToken);

        _ = await Sql.ExecuteAsync(
            dataSource,
            "CREATE TRIGGER " + name + " BEFORE INSERT ON webhook_deliveries FOR EACH ROW WHEN (NEW.subscription_id = '"
                + subscriptionId.ToString("D", CultureInfo.InvariantCulture) + "'::uuid) EXECUTE FUNCTION " + name + "()",
            cancellationToken: cancellationToken);

        return new OutboxRefusal(dataSource, name);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _ = await Sql.ExecuteAsync(_dataSource, "DROP TRIGGER IF EXISTS " + _name + " ON webhook_deliveries");
        _ = await Sql.ExecuteAsync(_dataSource, "DROP FUNCTION IF EXISTS " + _name + "()");
    }
}
