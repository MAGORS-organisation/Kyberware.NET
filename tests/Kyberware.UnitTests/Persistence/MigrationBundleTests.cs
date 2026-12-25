using Kyberware.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// The settings of the migration bundle, which runs from the control image before the services start.
/// </summary>
public sealed class MigrationBundleTests
{
    /// <summary>
    /// The first command locks the history table, also when there is nothing to migrate. A running <c>pg_dump</c> holds
    /// this table until it ends. If the bundle fails, Docker Compose starts neither the edge node nor the control plane.
    /// </summary>
    [Fact]
    public void ACommand_CanWaitForARunningBackup()
    {
        using KyberwareDbContext db = new KyberwareDesignTimeDbContextFactory().CreateDbContext([]);

        // The migration job of the Helm chart ends after 900 seconds (migrate.activeDeadlineSeconds).
        Assert.Equal(600, db.Database.GetCommandTimeout());
    }
}
