using Kyberware.Domain.Entities;
using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// The migrations and the model of EF Core say the same about the database.
/// </summary>
public sealed class ModelTests
{
    [Fact]
    public void TheMigrations_HaveEachChangeOfTheModel()
    {
        // The next generated migration would contain a change that is missing here, whatever it is about.
        using KyberwareDbContext db = new KyberwareDesignTimeDbContextFactory().CreateDbContext([]);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    /// <summary>
    /// The migration job of the Helm chart runs while the pods of <c>1.0.0-a3</c> still answer. <c>1.0.0-a3</c> reads
    /// <c>apps.min_app_version</c>, and it reads and writes <c>installs.login_key_hash</c>. A later release drops the columns,
    /// and it then removes this test.
    /// </summary>
    [Theory]
    [InlineData(typeof(App), "MinAppVersion", "apps", "min_app_version")]
    [InlineData(typeof(Install), "LoginKeyHash", "installs", "login_key_hash")]
    public void AColumnThatTheReleaseBeforeReads_Stays_AlthoughTheModelDoesNotHaveIt(
        Type entity,
        string property,
        string table,
        string column)
    {
        using KyberwareDbContext db = new KyberwareDesignTimeDbContextFactory().CreateDbContext([]);
        string script = db.GetService<IMigrator>().GenerateScript();

        Assert.Null(db.Model.FindEntityType(entity)!.FindProperty(property));
        Assert.Matches($@"CREATE TABLE {table} \([^;]*\b{column}\b", script);
        Assert.DoesNotContain("DROP COLUMN " + column, script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP INDEX ix_installs_login_key", script, StringComparison.OrdinalIgnoreCase);
    }
}
