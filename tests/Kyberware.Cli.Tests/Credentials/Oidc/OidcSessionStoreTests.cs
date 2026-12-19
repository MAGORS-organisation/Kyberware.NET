using System.Reflection;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class OidcSessionStoreTests
{
    private static readonly DateTimeOffset ExpiresAt = new(2026, 12, 1, 12, 5, 0, TimeSpan.Zero);

    public static TheoryData<int> AccessLengths => new()
    {
        1,
        OidcConstants.ChunkLength - 1,
        OidcConstants.ChunkLength,
        OidcConstants.ChunkLength + 1,
        OidcConstants.MaxTokenCharacters,
    };

    [Theory]
    [MemberData(nameof(AccessLengths))]
    public async Task A_session_round_trips_at_every_chunk_boundary(int accessLength)
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");
        string access = Token('a', accessLength);
        string? refresh = accessLength == OidcConstants.MaxTokenCharacters ? null : "refresh-" + Token('r', 40);

        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, access, refresh, ExpiresAt), TestContext.Current.CancellationToken);
        OidcSessionRead read = await sessions.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OidcSessionState.Read, read.State);
        Assert.NotNull(read.Session);
        SecretAssert.Same(access, read.Session.AccessToken);
        Assert.Equal(refresh, read.Session.RefreshToken);
        Assert.Equal(ExpiresAt, read.Session.ExpiresAt);
        Assert.Equal(OidcFixtures.SessionId, read.HeadSessionId);
        foreach ((string entry, string value) in Entries(store))
        {
            Assert.True(ProfileNames.IsValidEntry(entry), "An entry name is not valid.");
            Assert.True(value.Length <= CredentialSecrets.MaxLength, "An entry is longer than a store accepts.");
            Assert.True(CredentialSecrets.IsPrintableAscii(value), "An entry is not printable ASCII.");
        }
    }

    [Fact]
    public async Task A_session_without_a_refresh_token_or_expiry_round_trips()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "acme");

        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, "access", null, null), TestContext.Current.CancellationToken);
        OidcSessionRead read = await sessions.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Null(read.Session!.RefreshToken);
        Assert.Null(read.Session.ExpiresAt);
        Assert.Equal(
            "kyberware-oidc 1 0123456789abcdef " + (await store.ReadAsync("acme.oidc", TestContext.Current.CancellationToken))!.Split(' ')[3]
                + " 1 6 0 0",
            await store.ReadAsync("acme.oidc", TestContext.Current.CancellationToken));
        Assert.True(store.Contains("acme.oidc-1"));
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public async Task Nothing_stored_reads_as_none()
    {
        OidcSessionRead read = await new OidcSessionStore(new InMemoryCredentialStore(), "default").ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OidcSessionState.None, read.State);
        Assert.Null(read.HeadSessionId);
    }

    [Fact]
    public async Task A_chunk_of_another_generation_reads_as_unreadable_with_the_head_session_id()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");
        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, Token('a', OidcConstants.ChunkLength + 5), null, null), TestContext.Current.CancellationToken);
        string chunk = (await store.ReadAsync("default.oidc-2", TestContext.Current.CancellationToken))!;
        await store.SaveAsync("default.oidc-2", "ffffffff" + chunk[8..], TestContext.Current.CancellationToken);

        OidcSessionRead read = await sessions.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OidcSessionState.Unreadable, read.State);
        Assert.Equal(OidcFixtures.SessionId, read.HeadSessionId);
        Assert.Null(read.Session);
    }

    [Theory]
    [InlineData("kyberware-oidc 1 0123456789abcdef 00000000 1 6 0")]
    [InlineData("kyberware-oidc 2 0123456789abcdef 00000000 1 6 0 0")]
    [InlineData("kyberware-oidc 1 0123456789ABCDEF 00000000 1 6 0 0")]
    [InlineData("kyberware-oidc 1 0123456789abcdef 00000000 9 6 0 0")]
    [InlineData("kyberware-oidc  1 0123456789abcdef 00000000 1 6 0 0")]
    public async Task A_head_that_does_not_parse_reads_as_unreadable_without_a_session_id(string head)
    {
        InMemoryCredentialStore store = new();
        await store.SaveAsync("default.oidc", head, TestContext.Current.CancellationToken);

        OidcSessionRead read = await new OidcSessionStore(store, "default").ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OidcSessionState.Unreadable, read.State);
        Assert.Null(read.HeadSessionId);
    }

    [Fact]
    public async Task A_missing_chunk_or_a_length_mismatch_reads_as_unreadable()
    {
        InMemoryCredentialStore store = new();
        await store.SaveAsync("default.oidc", "kyberware-oidc 1 0123456789abcdef 0000abcd 2 6 0 0", TestContext.Current.CancellationToken);
        await store.SaveAsync("default.oidc-1", "0000abcd:access", TestContext.Current.CancellationToken);
        OidcSessionStore sessions = new(store, "default");

        OidcSessionRead missing = await sessions.ReadAsync(TestContext.Current.CancellationToken);
        await store.SaveAsync("default.oidc", "kyberware-oidc 1 0123456789abcdef 0000abcd 1 7 0 0", TestContext.Current.CancellationToken);
        OidcSessionRead mismatch = await sessions.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OidcSessionState.Unreadable, missing.State);
        Assert.Equal(OidcSessionState.Unreadable, mismatch.State);
    }

    [Fact]
    public async Task A_shorter_write_removes_the_chunks_it_no_longer_needs()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");
        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, Token('a', OidcConstants.ChunkLength * 3), null, null), TestContext.Current.CancellationToken);

        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, "short", null, null), TestContext.Current.CancellationToken);

        Assert.True(store.Contains("default.oidc-1"));
        Assert.False(store.Contains("default.oidc-2"));
        Assert.False(store.Contains("default.oidc-3"));
        Assert.Equal("short", (await sessions.ReadAsync(TestContext.Current.CancellationToken)).Session!.AccessToken);
    }

    [Fact]
    public async Task Tokens_too_long_to_store_are_refused_without_writing()
    {
        InMemoryCredentialStore store = new();

        CliException error = await Assert.ThrowsAsync<CliException>(() => new OidcSessionStore(store, "default").WriteAsync(
            new OidcSession(OidcFixtures.SessionId, Token('a', OidcConstants.MaxTokenCharacters), "r", null),
            TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task Removal_takes_only_the_recorded_session()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");

        Assert.Equal(StoredKeyRemoval.NotStored, await sessions.RemoveAsync(OidcFixtures.SessionId, TestContext.Current.CancellationToken));

        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, Token('a', OidcConstants.ChunkLength + 1), "r", null), TestContext.Current.CancellationToken);
        Assert.Equal(StoredKeyRemoval.NotRecorded, await sessions.RemoveAsync(null, TestContext.Current.CancellationToken));
        Assert.Equal(StoredKeyRemoval.DifferentKey, await sessions.RemoveAsync("fedcba9876543210", TestContext.Current.CancellationToken));
        Assert.Equal(3, store.Count);

        Assert.Equal(StoredKeyRemoval.Removed, await sessions.RemoveAsync(OidcFixtures.SessionId, TestContext.Current.CancellationToken));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task A_head_that_does_not_parse_is_removed_only_from_the_file_store()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore file = new(Path.Combine(scratch.FullPath, "credentials"));
        InMemoryCredentialStore keyring = new();
        foreach (ICredentialStore store in new ICredentialStore[] { file, keyring })
        {
            await store.SaveAsync("default.oidc", "garbage", TestContext.Current.CancellationToken);
            await store.SaveAsync("default.oidc-1", "x:chunk", TestContext.Current.CancellationToken);
        }

        Assert.Equal(StoredKeyRemoval.Removed, await new OidcSessionStore(file, "default").RemoveAsync(OidcFixtures.SessionId, TestContext.Current.CancellationToken));
        Assert.Equal(StoredKeyRemoval.DifferentKey, await new OidcSessionStore(keyring, "default").RemoveAsync(OidcFixtures.SessionId, TestContext.Current.CancellationToken));
        Assert.Null(await file.ReadAsync("default.oidc-1", TestContext.Current.CancellationToken));
        Assert.True(keyring.Contains("default.oidc-1"));
    }

    [Fact]
    public async Task A_snapshot_puts_back_what_the_store_held_and_removes_what_it_did_not()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");
        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, "old-access", null, null), TestContext.Current.CancellationToken);
        await store.SaveAsync("default", "the API key entry stays", TestContext.Current.CancellationToken);
        OidcStoreSnapshot snapshot = await sessions.SnapshotAsync(TestContext.Current.CancellationToken);

        await sessions.WriteAsync(new OidcSession("fedcba9876543210", Token('n', OidcConstants.ChunkLength * 2), "r", null), TestContext.Current.CancellationToken);
        await sessions.RestoreAsync(snapshot, TestContext.Current.CancellationToken);

        OidcSessionRead read = await sessions.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("old-access", read.Session!.AccessToken);
        Assert.Equal(OidcFixtures.SessionId, read.HeadSessionId);
        Assert.False(store.Contains("default.oidc-2"));
        Assert.True(store.Contains("default"));
        Assert.DoesNotContain("old-access", snapshot.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_snapshot_removes_every_entry_of_the_sign_in()
    {
        InMemoryCredentialStore store = new();
        OidcSessionStore sessions = new(store, "default");
        OidcStoreSnapshot snapshot = await sessions.SnapshotAsync(TestContext.Current.CancellationToken);
        await sessions.WriteAsync(new OidcSession(OidcFixtures.SessionId, "access", "r", null), TestContext.Current.CancellationToken);

        await sessions.RestoreAsync(snapshot, TestContext.Current.CancellationToken);

        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ToString_never_shows_a_token()
    {
        OidcSession session = new(OidcFixtures.SessionId, "sEcReT-access", "sEcReT-refresh", ExpiresAt);

        Assert.DoesNotContain("sEcReT", session.ToString(), StringComparison.Ordinal);
        Assert.Contains(OidcFixtures.SessionId, session.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A token of one repeated character.</summary>
    private static string Token(char c, int length) => new(c, length);

    /// <summary>Every entry an in-memory store holds; the store has no listing of its own.</summary>
    private static List<(string Entry, string Value)> Entries(InMemoryCredentialStore store)
    {
        FieldInfo? field = typeof(InMemoryCredentialStore).GetField("_secrets", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        IEnumerable<KeyValuePair<string, string>> secrets =
            Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, string>>>(field.GetValue(store));
        return secrets.Select(pair => (pair.Key, pair.Value)).ToList();
    }
}
