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
public static class OutboxRefusal
{
    /// <summary>Starts refusing the outbox rows of a subscription.</summary>
    /// <param name="dataSource">The test database.</param>
    /// <param name="subscriptionId">The subscription whose rows are refused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle that stops the refusal when disposed.</returns>
    public static Task<WriteFault> BeginAsync(
        NpgsqlDataSource dataSource,
        Guid subscriptionId,
        CancellationToken cancellationToken) =>
        WriteFault.RefuseInsertsAsync(dataSource, "webhook_deliveries", RowsOf(subscriptionId), cancellationToken);

    /// <summary>The trigger condition that matches the outbox rows of one subscription.</summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <returns>A condition on <c>NEW</c> for <see cref="WriteFault"/>.</returns>
    public static string RowsOf(Guid subscriptionId) =>
        "NEW.subscription_id = '" + subscriptionId.ToString("D", CultureInfo.InvariantCulture) + "'::uuid";
}
