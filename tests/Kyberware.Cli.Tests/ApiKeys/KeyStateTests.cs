using System.Text.Json.Nodes;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.ApiKeys;

public sealed class KeyStateTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.DefaultNow;

    [Fact]
    public void A_key_without_expiry_or_revocation_is_active()
    {
        Assert.Equal(KeyState.Active, KeyState.Of(Key(), Now));
        Assert.Equal("active", KeyState.Active);
    }

    [Fact]
    public void A_key_expires_at_its_expiry_instant()
    {
        ApiKeyResponse key = Key(expiresAt: "2026-12-01T12:00:00+00:00");

        Assert.Equal(KeyState.Active, KeyState.Of(key, Now.AddTicks(-1)));
        Assert.Equal(KeyState.Expired, KeyState.Of(key, Now));
        Assert.Equal("expired", KeyState.Expired);
    }

    [Fact]
    public void Revocation_comes_before_expiry()
    {
        ApiKeyResponse key = Key(expiresAt: "2026-11-01T00:00:00+00:00", revokedAt: "2026-10-01T00:00:00+00:00");

        Assert.Equal(KeyState.Revoked, KeyState.Of(key, Now));
        Assert.Equal("revoked", KeyState.Revoked);
    }

    [Fact]
    public void The_expiry_is_never_or_the_local_time()
    {
        Assert.Equal("never", KeyState.ExpiresText(Key(), TimeZoneInfo.Utc));
        Assert.Equal(
            "2027-03-01 13:00",
            KeyState.ExpiresText(Key(expiresAt: "2027-03-01T12:00:00+00:00"), FixedTimeProvider.CentralTestZone()));
    }

    [Fact]
    public void Expires_within_counts_active_keys_whose_expiry_is_inside_the_window()
    {
        TimeSpan window = TimeSpan.FromDays(14);

        Assert.True(KeyState.ExpiresWithin(Key(expiresAt: "2026-12-15T12:00:00+00:00"), Now, window));
        Assert.True(KeyState.ExpiresWithin(Key(expiresAt: "2026-12-01T12:00:01+00:00"), Now, window));
        Assert.False(KeyState.ExpiresWithin(Key(expiresAt: "2026-12-15T12:00:01+00:00"), Now, window));
        Assert.False(KeyState.ExpiresWithin(Key(), Now, window));
        Assert.False(KeyState.ExpiresWithin(Key(expiresAt: "2026-12-01T12:00:00+00:00"), Now, window));
        Assert.False(KeyState.ExpiresWithin(
            Key(expiresAt: "2026-12-10T12:00:00+00:00", revokedAt: "2026-11-30T12:00:00+00:00"),
            Now,
            window));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("Owner")]
    [InlineData("owner", "keys:write")]
    [InlineData("owner", "links:read", "keys:write")]
    [InlineData("owner", "KEYS:WRITE")]
    public void An_active_owner_key_with_no_scopes_or_keys_write_can_manage_keys(string role, params string[] scopes)
    {
        Assert.True(KeyState.CanManageKeys(Key(role, scopes), Now));
    }

    [Theory]
    [InlineData("owner", "keys:read")]
    [InlineData("owner", "links:read", "links:write")]
    [InlineData("admin")]
    [InlineData("admin", "keys:write")]
    [InlineData("editor")]
    [InlineData("viewer")]
    public void Other_keys_cannot_manage_keys(string role, params string[] scopes)
    {
        Assert.False(KeyState.CanManageKeys(Key(role, scopes), Now));
    }

    [Fact]
    public void Expired_and_revoked_owner_keys_cannot_manage_keys()
    {
        Assert.False(KeyState.CanManageKeys(Key(expiresAt: "2026-12-01T12:00:00+00:00"), Now));
        Assert.False(KeyState.CanManageKeys(Key(revokedAt: "2026-11-30T12:00:00+00:00"), Now));
    }

    [Fact]
    public void Owner_keys_expiry_is_the_latest_expiry_when_every_capable_key_expires()
    {
        ApiKeyResponse[] keys =
        [
            Key(expiresAt: "2026-12-10T12:00:00+00:00"),
            Key(expiresAt: "2027-01-10T12:00:00+00:00", scopes: ["keys:write"]),
            Key("owner", ["links:read"]),
            Key("admin"),
            Key(revokedAt: "2026-11-01T00:00:00+00:00"),
            Key(expiresAt: "2026-11-30T00:00:00+00:00"),
        ];

        Assert.Equal(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero), KeyState.OwnerKeysExpiry(keys, Now));
    }

    [Fact]
    public void Owner_keys_expiry_is_null_when_a_capable_key_never_expires()
    {
        ApiKeyResponse[] keys = [Key(expiresAt: "2026-12-10T12:00:00+00:00"), Key()];

        Assert.Null(KeyState.OwnerKeysExpiry(keys, Now));
    }

    [Fact]
    public void Owner_keys_expiry_is_null_when_no_key_can_manage_keys()
    {
        ApiKeyResponse[] keys = [Key("owner", ["links:read"], expiresAt: "2026-12-10T12:00:00+00:00"), Key("admin")];

        Assert.Null(KeyState.OwnerKeysExpiry(keys, Now));
        Assert.Null(KeyState.OwnerKeysExpiry([], Now));
    }

    [Fact]
    public void The_workspace_fixtures_have_the_states_their_names_say()
    {
        Assert.True(KeyState.CanManageKeys(Read(WorkspaceFixtures.InUseKeyObject()), Now));
        Assert.True(KeyState.CanManageKeys(Read(WorkspaceFixtures.BootstrapKeyObject()), Now));
        Assert.False(KeyState.CanManageKeys(Read(WorkspaceFixtures.ScopedOwnerKeyObject()), Now));
        Assert.False(KeyState.CanManageKeys(Read(WorkspaceFixtures.EditorKeyObject()), Now));
        Assert.Equal(KeyState.Revoked, KeyState.Of(Read(WorkspaceFixtures.RevokedKeyObject()), Now));
        Assert.Equal(KeyState.Expired, KeyState.Of(Read(WorkspaceFixtures.ExpiredKeyObject()), Now));
    }

    private static ApiKeyResponse Key(
        string role = "owner",
        string[]? scopes = null,
        string? expiresAt = null,
        string? revokedAt = null) =>
        Read(WorkspaceFixtures.ApiKeyObject("laptop", "AbCd1234", role, scopes: scopes, expiresAt: expiresAt, revokedAt: revokedAt));

    private static ApiKeyResponse Read(JsonObject json) => WorkspaceFixtures.Read<ApiKeyResponse>(json);
}
