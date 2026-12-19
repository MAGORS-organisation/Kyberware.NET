using Kyberware.Domain.Entities;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.IntegrationTests.Persistence;

/// <summary>
/// The edge's claim code upsert, against the real <c>uq_claim_codes_tenant_hash</c> index.
/// </summary>
/// <remarks>
/// <para>
/// A six character code is eventually drawn twice in one tenant. A spent row (expired or consumed) is
/// taken over by the new click; a live one is left alone, and the writer has to say so, because the
/// page would otherwise show the second visitor a code that redeems as the first visitor's click.
/// </para>
/// <para>
/// What the writer reports is PostgreSQL's affected-row count for <c>INSERT … ON CONFLICT DO UPDATE …
/// WHERE</c>, which is zero when the conflict's <c>WHERE</c> refuses the update. That is a property of the
/// server, not of the driver, and only a real server shows it.
/// </para>
/// </remarks>
public sealed class ClaimCodeWriterTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

    [RequiresDockerFact]
    public async Task TryWrite_ANewCode_StoresItAndSaysSo()
    {
        Guid tenantId = Guid.CreateVersion7();
        DapperClaimCodeWriter writer = Writer();

        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-a", IssuedAt), Ct));

        Assert.Equal("click-a|live", await SingleRowAsync(tenantId));
    }

    [RequiresDockerFact]
    public async Task TryWrite_TheSameCodeWhileTheFirstIsLive_StoresNothingAndSaysSo()
    {
        Guid tenantId = Guid.CreateVersion7();
        DapperClaimCodeWriter writer = Writer();

        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-a", IssuedAt), Ct));

        // Ten minutes later, well inside the first code's hour.
        bool written = await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-b", IssuedAt.AddMinutes(10)), Ct);

        Assert.False(written);
        Assert.Equal("click-a|live", await SingleRowAsync(tenantId));
        Assert.Equal(
            (IssuedAt + Ttl).UtcDateTime,
            await Sql.ScalarAsync<DateTime>(
                Database.DataSource,
                "SELECT expires_at FROM claim_codes WHERE tenant_id = $1",
                [tenantId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task TryWrite_TheSameCodeAfterTheFirstExpired_TakesTheRowOver()
    {
        Guid tenantId = Guid.CreateVersion7();
        DapperClaimCodeWriter writer = Writer();

        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-a", IssuedAt), Ct));

        // Exactly at the first code's expiry: it is spent from that instant on.
        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-b", IssuedAt + Ttl), Ct));

        Assert.Equal("click-b|live", await SingleRowAsync(tenantId));
    }

    [RequiresDockerFact]
    public async Task TryWrite_TheSameCodeAfterTheFirstWasRedeemed_TakesTheRowOverUnspent()
    {
        Guid tenantId = Guid.CreateVersion7();
        DapperClaimCodeWriter writer = Writer();

        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-a", IssuedAt), Ct));

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE claim_codes SET consumed_at = $1 WHERE tenant_id = $2",
            [IssuedAt.AddMinutes(5), tenantId],
            Ct);

        Assert.Equal("click-a|consumed", await SingleRowAsync(tenantId));

        Assert.True(await writer.TryWriteAsync(Code(tenantId, Hash(1), "click-b", IssuedAt.AddMinutes(10)), Ct));

        Assert.Equal("click-b|live", await SingleRowAsync(tenantId));
    }

    [RequiresDockerFact]
    public async Task TryWrite_TheSameCodeInAnotherTenant_IsStoredForBoth()
    {
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        DapperClaimCodeWriter writer = Writer();

        Assert.True(await writer.TryWriteAsync(Code(first, Hash(1), "click-a", IssuedAt), Ct));
        Assert.True(await writer.TryWriteAsync(Code(second, Hash(1), "click-b", IssuedAt), Ct));

        Assert.Equal("click-a|live", await SingleRowAsync(first));
        Assert.Equal("click-b|live", await SingleRowAsync(second));
    }

    private DapperClaimCodeWriter Writer() => new(Database.DataSource, new FastPersistenceOptions());

    /// <summary>The one row of a tenant as <c>click_id|live</c> or <c>click_id|consumed</c>.</summary>
    private async Task<string> SingleRowAsync(Guid tenantId) =>
        Assert.Single(await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT click_id || '|' || CASE WHEN consumed_at IS NULL THEN 'live' ELSE 'consumed' END
            FROM claim_codes
            WHERE tenant_id = $1
            """,
            [tenantId],
            Ct));

    /// <summary>A stand-in for the keyed hash of one code; equal seeds are the same code.</summary>
    private static byte[] Hash(byte seed)
    {
        byte[] hash = new byte[32];
        Array.Fill(hash, seed);
        return hash;
    }

    private static ClaimCodeRecord Code(Guid tenantId, byte[] hash, string clickId, DateTimeOffset createdAt) => new()
    {
        Id = Guid.CreateVersion7(createdAt),
        TenantId = tenantId,
        CodeHash = hash,
        ClickId = clickId,
        LinkId = 42L,
        CreatedAt = createdAt,
        ExpiresAt = createdAt + Ttl,
    };
}
