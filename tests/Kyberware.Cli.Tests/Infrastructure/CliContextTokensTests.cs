using System.Net;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>The token source the CLI creates itself for a single sign-on profile (<c>CliContext.Tokens.cs</c>).</summary>
public sealed class CliContextTokensTests
{
    [Fact]
    public async Task A_single_sign_on_profile_gets_an_OIDC_token_source_without_reading_the_store()
    {
        using CliHarness cli = new();
        CountingStore store = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = store;
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access: null, refresh: null, expiresAt: null);
        CliContext context = cli.CreateContext("whoami");

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        Assert.IsType<OidcTokenSource>(profile.Tokens);
        Assert.Equal(CredentialKind.Token, context.CredentialKind);
        Assert.Null(profile.Credential);
        Assert.Equal(store.Name, profile.CredentialSource);
        Assert.Equal(0, store.Reads);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Incomplete_settings_still_get_a_source_which_words_the_failure()
    {
        using CliHarness cli = new();
        ConfigStore config = new(cli.CreateEnvironment());
        CliConfig loaded = await config.LoadAsync(TestContext.Current.CancellationToken);
        loaded.Profiles["acme"] = new ProfileSettings { Server = CliHarness.Server, SignIn = ProfileSettings.OidcSignIn };
        await config.SaveAsync(loaded, TestContext.Current.CancellationToken);
        CliContext context = cli.CreateContext("whoami", "--profile", "acme");

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => profile.Tokens!.GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken));

        Assert.IsType<OidcTokenSource>(profile.Tokens);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("You are not signed in with profile acme: there is no stored sign-in.", error.Message);
        Assert.Equal("Sign in with `kyberware login --profile acme`.", error.Hint);
    }

    [Fact]
    public async Task The_first_token_of_a_source_over_an_empty_store_is_not_signed_in()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access: null, refresh: null, expiresAt: null);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            ["✗ You are not signed in: there is no stored sign-in.", "  Sign in with `kyberware login`."],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Only_a_keyring_that_resolved_to_the_fallback_file_is_out_of_reach()
    {
        using CliHarness cli = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = new FileCredentialStore(Path.Combine(cli.ScratchPath, "fallback"), isFallback: true);
        cli.StoresByKind[CredentialStoreFactory.FileKind] = new FileCredentialStore(Path.Combine(cli.ScratchPath, "files"));
        _ = await OidcFixtures.SeedSessionAsync(cli, "keyring", OidcFixtures.AccessToken(), null, null);
        _ = await OidcFixtures.SeedSessionAsync(cli, "file", OidcFixtures.AccessToken(), null, null, credentialStore: CredentialStoreFactory.FileKind);

        IAccessTokenSource keyring = await SourceAsync(cli, "keyring");
        IAccessTokenSource file = await SourceAsync(cli, "file");

        CliException error = await Assert.ThrowsAsync<CliException>(() => keyring.GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken));
        Assert.Equal(
            "The sign-in of profile keyring is in the operating system keyring, which is not available in this session.",
            error.Message);
        SecretAssertSame(OidcFixtures.AccessToken(), await file.GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_source_writes_nothing_to_the_console_while_it_renews()
    {
        using CliHarness cli = new();
        string old = OidcFixtures.AccessToken(subject: "old");
        string renewed = OidcFixtures.AccessToken(subject: "renewed");
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, old, OidcFixtures.RefreshToken, cli.Now.AddSeconds(5));
        cli.Answer(HttpMethod.Post, OidcFixtures.TokenPath, HttpStatusCode.OK, OidcFixtures.TokenAnswer(renewed));
        CliContext context = cli.CreateContext("whoami", "--verbose");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        SecretAssertSame(renewed, await profile.Tokens!.GetAsync(TokenSourceLog.None, TestContext.Current.CancellationToken));

        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Stderr);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath));
    }

    private static async Task<IAccessTokenSource> SourceAsync(CliHarness cli, string profile)
    {
        CliContext context = cli.CreateContext("whoami", "--profile", profile);
        ResolvedProfile resolved = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return resolved.Tokens!;
    }

    private static void SecretAssertSame(string expected, string actual) =>
        Assert.True(string.Equals(expected, actual, StringComparison.Ordinal), "The token differs from the one stored.");

    /// <summary>An in-memory store that counts its reads.</summary>
    private sealed class CountingStore : ICredentialStore
    {
        private readonly InMemoryCredentialStore _inner = new();
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public string Name => "Counting store";

        public Task SaveAsync(string profile, string secret, CancellationToken cancellationToken) => _inner.SaveAsync(profile, secret, cancellationToken);

        public Task<string?> ReadAsync(string profile, CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _reads);
            return _inner.ReadAsync(profile, cancellationToken);
        }

        public Task<bool> DeleteAsync(string profile, CancellationToken cancellationToken) => _inner.DeleteAsync(profile, cancellationToken);
    }
}
