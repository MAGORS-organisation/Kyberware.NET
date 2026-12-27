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
    /// The migration job of the Helm chart runs while the pods of <c>1.0.0-a3</c> still answer, and <c>1.0.0-a3</c> reads
    /// <c>apps.min_app_version</c>. A later release drops the column, and it then removes this test.
    /// </summary>
    [Fact]
    public void AColumnThatTheReleaseBeforeReads_Stays_AlthoughTheModelDoesNotHaveIt()
    {
        using KyberwareDbContext db = new KyberwareDesignTimeDbContextFactory().CreateDbContext([]);
        string script = db.GetService<IMigrator>().GenerateScript();

        Assert.Null(db.Model.FindEntityType(typeof(App))?.FindProperty("MinAppVersion"));
        Assert.Contains("min_app_version", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP COLUMN min_app_version", script, StringComparison.OrdinalIgnoreCase);
    }
}
