using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.ApiKeys;

public sealed class BootstrapKeyTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.DefaultNow;

    [Fact]
    public void The_bootstrap_key_in_place_is_a_risk()
    {
        Assert.True(BootstrapKey.IsRisk(WorkspaceFixtures.Read<ApiKeyResponse>(WorkspaceFixtures.BootstrapKeyObject()), Now));
        Assert.Equal("root-bootstrap", BootstrapKey.DefaultName);
    }

    [Theory]
    [InlineData("Root-Bootstrap")]
    [InlineData("ROOT-BOOTSTRAP")]
    [InlineData(" root-bootstrap ")]
    public void The_name_is_compared_ignoring_case(string name)
    {
        Assert.True(BootstrapKey.IsRisk(Key(name), Now));
    }

    [Theory]
    [InlineData("root-bootstrap-2")]
    [InlineData("bootstrap")]
    [InlineData("laptop")]
    public void A_key_of_another_name_is_not_recognized(string name)
    {
        Assert.False(BootstrapKey.IsRisk(Key(name), Now));
    }

    [Fact]
    public void A_bootstrap_key_with_an_expiry_is_not_a_risk()
    {
        Assert.False(BootstrapKey.IsRisk(Key(expiresAt: "2027-03-01T12:00:00+00:00"), Now));
    }

    [Fact]
    public void A_revoked_bootstrap_key_is_not_a_risk()
    {
        Assert.False(BootstrapKey.IsRisk(Key(revokedAt: "2026-11-30T12:00:00+00:00"), Now));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("editor")]
    [InlineData("viewer")]
    public void A_key_of_another_role_is_not_a_risk(string role)
    {
        Assert.False(BootstrapKey.IsRisk(Key(role: role), Now));
    }

    private static ApiKeyResponse Key(
        string name = "root-bootstrap",
        string role = "owner",
        string? expiresAt = null,
        string? revokedAt = null) =>
        WorkspaceFixtures.Read<ApiKeyResponse>(
            WorkspaceFixtures.ApiKeyObject(
                name,
                WorkspaceFixtures.BootstrapPrefix,
                role,
                WorkspaceFixtures.BootstrapKeyId,
                expiresAt: expiresAt,
                revokedAt: revokedAt));
}
