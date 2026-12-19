using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class InMemoryCredentialStoreTests
{
    private const string Secret = "kyberware_AbCd1234_test-only-not-a-real-secret-0000000000000000";

    [Fact]
    public async Task Save_read_and_delete_round_trip()
    {
        InMemoryCredentialStore store = new();

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        Assert.True(store.Contains("default"));
        SecretAssert.Same(Secret, await store.ReadAsync("default", TestContext.Current.CancellationToken));
        Assert.True(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
        Assert.False(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("default", TestContext.Current.CancellationToken));
        Assert.False(store.Contains("default"));
    }

    [Fact]
    public async Task Profiles_are_kept_apart()
    {
        InMemoryCredentialStore store = new();

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await store.SaveAsync("staging", Secret + "-staging", TestContext.Current.CancellationToken);
        await store.DeleteAsync("default", TestContext.Current.CancellationToken);

        Assert.Null(await store.ReadAsync("default", TestContext.Current.CancellationToken));
        SecretAssert.Same(Secret + "-staging", await store.ReadAsync("staging", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Invalid_input_is_a_usage_error()
    {
        InMemoryCredentialStore store = new();

        CliException badProfile = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync("Not Valid", Secret, TestContext.Current.CancellationToken));
        CliException badSecret = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync("default", "", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, badProfile.ExitCode);
        Assert.Equal(ExitCodes.Usage, badSecret.ExitCode);
        Assert.False(store.Contains("default"));
    }

    [Fact]
    public async Task ToString_does_not_reveal_a_stored_credential()
    {
        InMemoryCredentialStore store = new();

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(Secret, store.ToString(), StringComparison.Ordinal);
        Assert.Equal("In-memory store", store.Name);
    }

    [Fact]
    public async Task Entries_with_a_suffix_are_kept_apart_from_the_profile()
    {
        InMemoryCredentialStore store = new();

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await store.SaveAsync("default.oidc", Secret + "-session", TestContext.Current.CancellationToken);

        Assert.True(store.Contains("default.oidc"));
        SecretAssert.Same(Secret + "-session", await store.ReadAsync("default.oidc", TestContext.Current.CancellationToken));
        Assert.True(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
        Assert.True(store.Contains("default.oidc"));
    }

    [Theory]
    [InlineData(".oidc")]
    [InlineData("default.")]
    [InlineData("default.oidc.1")]
    public async Task An_invalid_entry_is_a_usage_error(string entry)
    {
        InMemoryCredentialStore store = new();

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync(entry, Secret, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task A_credential_of_2048_characters_is_stored_and_one_more_is_refused()
    {
        InMemoryCredentialStore store = new();
        string longest = new('t', 2048);

        await store.SaveAsync("default.oidc-1", longest, TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync("default.oidc-2", longest + "t", TestContext.Current.CancellationToken));

        SecretAssert.Same(longest, await store.ReadAsync("default.oidc-1", TestContext.Current.CancellationToken));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.False(store.Contains("default.oidc-2"));
    }
}
