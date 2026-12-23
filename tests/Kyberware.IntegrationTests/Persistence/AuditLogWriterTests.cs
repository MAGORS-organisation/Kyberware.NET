using Kyberware.Domain.Entities;
using Kyberware.Persistence;
using Kyberware.Persistence.Repositories;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kyberware.IntegrationTests.Persistence;

/// <summary>
/// The contract of <see cref="AuditLogWriter"/> against a real PostgreSQL: the only way to write an entry
/// is to hand over the change it records, and the two are one transaction.
/// </summary>
public sealed class AuditLogWriterTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task AChangeAndItsEntry_AreStoredTogether_AndTheEntryReadsBack()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());
        AuditLogWriter audit = scope.Resolve<AuditLogWriter>();

        string answer = await audit.RecordAsync(
            async token =>
            {
                await AddCampaignAsync(scope.Db, "spring", token);
                return "stored";
            },
            static result => Entry("""{"answer":"stored"}"""),
            Ct);

        Assert.Equal("stored", answer);
        Assert.Equal(["spring"], await CampaignsAsync());

        AuditLogEntry entry = Assert.Single(await audit.ReadAsync("template", "42", 10, Ct));
        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.Equal("template.created", entry.Action);
        Assert.Equal("api_key", entry.ActorType);
        Assert.Equal("""{"answer": "stored"}""", entry.Metadata);
        Assert.NotEqual(default, entry.OccurredAt);
    }

    [RequiresDockerFact]
    public async Task AChangeThatDescribesNothing_LeavesNoEntry()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());

        bool changed = await scope.Resolve<AuditLogWriter>().RecordAsync(
            static _ => Task.FromResult(false),
            static done => done ? Entry() : null,
            Ct);

        Assert.False(changed);
        Assert.Equal(0, await EntriesAsync());
    }

    [RequiresDockerFact]
    public async Task AnEntryThatNamesAnEndUser_IsRefused_AndUndoesTheChange()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());

        _ = await Assert.ThrowsAsync<ArgumentException>(() => scope.Resolve<AuditLogWriter>().RecordAsync(
            token => AddCampaignAsync(scope.Db, "spring", token),
            static _ => Entry("""{"install_id":"42"}"""),
            Ct));

        Assert.Empty(await CampaignsAsync());
        Assert.Equal(0, await EntriesAsync());
    }

    [RequiresDockerFact]
    public async Task ARefusedEntry_IsNotStoredByALaterSaveOnTheSameContext()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());

        await using (await WriteFault.RefuseInsertsAsync(Database.DataSource, "audit_log", "true", Ct))
        {
            _ = await Assert.ThrowsAsync<DbUpdateException>(() => scope.Resolve<AuditLogWriter>().RecordAsync(
                token => AddCampaignAsync(scope.Db, "spring", token),
                static _ => Entry(),
                Ct));
        }

        // The context lives as long as the request. An entry left in it would go out with the next save
        // and record a change that was rolled back.
        _ = await AddCampaignAsync(scope.Db, "summer", Ct);

        Assert.Equal(["summer"], await CampaignsAsync());
        Assert.Equal(0, await EntriesAsync());
    }

    [RequiresDockerFact]
    public async Task AChangeStagedBeforehand_IsRefused_BecauseItWouldBeLost()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());
        _ = scope.Db.Campaigns.Add(new Campaign { Name = "spring" });

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<AuditLogWriter>().RecordAsync(
            token => scope.Db.SaveChangesAsync(token),
            static _ => Entry(),
            Ct));

        Assert.Empty(await CampaignsAsync());
        Assert.Equal(0, await EntriesAsync());
    }

    [RequiresDockerFact]
    public async Task AChange_ReadsTheDatabase_NotWhatTheContextLoadedBefore()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());
        _ = await AddCampaignAsync(scope.Db, "spring", Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE campaigns SET name = 'summer'", cancellationToken: Ct);

        string? read = await scope.Resolve<AuditLogWriter>().RecordAsync(
            async token => (await scope.Db.Campaigns.SingleAsync(token)).Name,
            static _ => null,
            Ct);

        Assert.Equal("summer", read);
    }

    [RequiresDockerFact]
    public async Task AChangeRecordedInsideATransaction_IsPartOfIt()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.Open(Database, await TenantAsync());

        await scope.Db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await scope.Db.Database.BeginTransactionAsync(Ct);

            _ = await scope.Resolve<AuditLogWriter>().RecordAsync(
                token => AddCampaignAsync(scope.Db, "spring", token),
                static _ => Entry(),
                Ct);

            await transaction.RollbackAsync(Ct);
        });

        Assert.Empty(await CampaignsAsync());
        Assert.Equal(0, await EntriesAsync());
    }

    private static AuditLogEntry Entry(string metadata = "{}") => new()
    {
        Action = "template.created",
        SubjectType = "template",
        SubjectId = "42",
        ActorType = "api_key",
        Metadata = metadata,
    };

    private static async Task<int> AddCampaignAsync(KyberwareDbContext db, string name, CancellationToken cancellationToken)
    {
        _ = db.Campaigns.Add(new Campaign { Name = name });

        return await db.SaveChangesAsync(cancellationToken);
    }

    private Task<Guid> TenantAsync() => TestSeed.TenantAsync(Database, "audit-writer", cancellationToken: Ct);

    private Task<IReadOnlyList<string>> CampaignsAsync() =>
        Sql.StringsAsync(Database.DataSource, "SELECT name FROM campaigns ORDER BY name", cancellationToken: Ct);

    private Task<long> EntriesAsync() =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log", cancellationToken: Ct);
}
