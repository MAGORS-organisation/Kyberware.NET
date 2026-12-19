using System.Net;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Credentials;
using Kyberware.Cli.Tests.Credentials.Oidc;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands;

public sealed class LogoutCommandTests
{
    /// <summary>How every command ends the sentence on an entry it left in place: why it stays.</summary>
    internal const string WhyLeftInPlace = ", which was left in place, because another configuration directory may use it.";

    /// <summary>The line after that sentence: what the user may do.</summary>
    internal const string RemoveItByHand = "  If no other configuration directory uses it, remove it by hand.";

    [Fact]
    public async Task Leaves_the_key_of_another_configuration_directory_under_the_same_profile_name_alone()
    {
        using CliHarness cli = new();

        // Configuration directory B signed in to its profile ci. Keyring entries are named after the
        // profile alone, so directory A finds B's key under the same name.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        // Directory A creates its own profile ci with a key that is never stored: no prefix is recorded.
        await SignInFromEnvironmentAsync(cli, "ci");

        int exit = await cli.RunAsync("logout", "--profile", "ci");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        Assert.Equal(
            [
                "· There is no key recorded for profile ci, so nothing was removed.",
                "  The In-memory store entry for profile ci holds a key (prefix EfGh5678)" + WhyLeftInPlace,
                RemoveItByHand,
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Leaves_a_key_with_another_prefix_in_place_and_still_signs_out()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("ci", role: "owner", scopes: []);

        // Another configuration directory has since signed in to its own profile ci.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout", "--profile", "ci");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        Assert.Equal(
            [
                "· Profile ci has no stored key of its own, so nothing was removed.",
                "  The In-memory store entry for profile ci holds a different key (prefix EfGh5678)" + WhyLeftInPlace,
                RemoveItByHand,
            ],
            cli.StdoutLines);

        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles["ci"];
        Assert.Equal(CliHarness.Server, profile.Server);
        Assert.Null(profile.KeyPrefix);
        Assert.Null(profile.Role);
        Assert.Null(profile.Scopes);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Leaves_a_stored_value_that_is_not_an_API_key_in_place_without_showing_it()
    {
        const string Credential = "legacy-credential-value";
        using CliHarness cli = new();
        await cli.SeedProfileAsync("ci");
        await cli.Store.SaveAsync("ci", Credential, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout", "--profile", "ci");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(cli.Store.Contains("ci"));
        Assert.Contains(
            "The In-memory store entry for profile ci holds a different credential" + WhyLeftInPlace,
            cli.Stdout,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Credential, cli.Stdout + cli.Stderr, StringComparison.Ordinal);
        Assert.Null((await cli.LoadConfigAsync()).Profiles["ci"].KeyPrefix);
    }

    [Fact]
    public async Task All_removes_only_the_keys_the_profiles_recorded()
    {
        using CliHarness cli = new();

        // alpha holds its own key; beta recorded a key, but the entry now holds another directory's;
        // gamma recorded none, and the entry under its name belongs to another directory; delta has
        // nothing stored at all.
        await cli.SeedProfileAsync("alpha", "https://alpha.example.test", role: "owner", scopes: []);
        await cli.SeedProfileAsync("beta", "https://beta.example.test", current: false, role: "owner", scopes: []);
        await cli.Store.SaveAsync("beta", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        await cli.SeedProfileAsync("gamma", "https://gamma.example.test", withKey: false, current: false);
        await cli.Store.SaveAsync("gamma", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        await cli.SeedProfileAsync("delta", "https://delta.example.test", withKey: false, current: false);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.Store.Contains("alpha"));
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("beta", TestContext.Current.CancellationToken));
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("gamma", TestContext.Current.CancellationToken));
        Assert.Equal(
            [
                "✓ Signed out: removed the stored key of 1 profile.",
                "· The In-memory store entry for profile beta holds a different key (prefix EfGh5678)" + WhyLeftInPlace,
                RemoveItByHand,
                "· There is no key recorded for profile gamma, so nothing was removed.",
                "  The In-memory store entry for profile gamma holds a key (prefix EfGh5678)" + WhyLeftInPlace,
                RemoveItByHand,
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);

        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(4, config.Profiles.Count);
        Assert.All(config.Profiles.Values, profile => Assert.Null(profile.KeyPrefix));
        Assert.Null(config.Profiles["beta"].Role);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task All_with_only_entries_of_other_directories_removes_nothing()
    {
        using CliHarness cli = new();
        await SignInFromEnvironmentAsync(cli, "ci");
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(cli.Store.Contains("ci"));
        Assert.Equal(
            [
                "· No profile had a stored key or sign-in of its own, so nothing was removed.",
                "· There is no key recorded for profile ci, so nothing was removed.",
                "  The In-memory store entry for profile ci holds a key (prefix EfGh5678)" + WhyLeftInPlace,
                RemoveItByHand,
            ],
            cli.StdoutLines);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Names_the_file_store_as_a_place_in_the_sentence()
    {
        using CliHarness cli = new();
        FileCredentialStore file = new(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = file;
        await cli.SeedProfileAsync(ProfileNames.Default, withKey: false);
        await file.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.StartsWith(
            "✓ Signed out of profile default: the key was removed from the credentials file. The profile keeps the server",
            cli.Stdout,
            StringComparison.Ordinal);
        Assert.False(File.Exists(file.PathFor(ProfileNames.Default)));
    }

    [Fact]
    public async Task Removes_the_stored_key_and_keeps_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, role: "owner", scopes: []);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(0, cli.Store.Count);
        Assert.StartsWith("✓ Signed out of profile default", cli.Stdout, StringComparison.Ordinal);

        CliConfig config = await cli.LoadConfigAsync();
        ProfileSettings profile = config.Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.Server, profile.Server);
        Assert.Null(profile.KeyPrefix);
        Assert.Null(profile.Role);
        Assert.Equal(ProfileNames.Default, config.CurrentProfile);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Removes_only_the_key_of_the_profile_named()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);

        int exit = await cli.RunAsync("logout", "--profile", "staging");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        Assert.False(cli.Store.Contains("staging"));
    }

    [Fact]
    public async Task All_removes_the_key_of_every_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(0, cli.Store.Count);
        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(2, config.Profiles.Count);
        Assert.Contains("2 profiles", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_signs_out_of_every_profile_it_can_and_names_the_one_it_cannot()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("alpha", "https://alpha.example.test", role: "owner", scopes: []);
        await cli.SeedProfileAsync("gamma", "https://gamma.example.test", current: false, role: "owner", scopes: []);
        ConfigStore configStore = new(cli.CreateEnvironment());
        CliConfig seeded = await configStore.LoadAsync(TestContext.Current.CancellationToken);
        seeded.Profiles["beta"] = new ProfileSettings
        {
            Server = "https://beta.example.test",
            CredentialStore = "vault",
            KeyPrefix = CliHarness.KeyPrefix,
        };
        await configStore.SaveAsync(seeded, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.False(cli.Store.Contains("alpha"));
        Assert.False(cli.Store.Contains("gamma"), "A profile after the failing one was not signed out.");
        Assert.Contains("✓ Signed out: removed the stored keys of 2 profiles.", cli.StdoutLines);
        Assert.Contains("✗ Profile beta was not signed out. Unknown credential store 'vault'.", cli.Stderr, StringComparison.Ordinal);

        CliConfig config = await cli.LoadConfigAsync();
        Assert.Null(config.Profiles["alpha"].KeyPrefix);
        Assert.Null(config.Profiles["alpha"].Role);
        Assert.Null(config.Profiles["gamma"].KeyPrefix);
        Assert.Equal(CliHarness.KeyPrefix, config.Profiles["beta"].KeyPrefix);
    }

    [Fact]
    public async Task Without_a_keyring_a_key_kept_in_the_keyring_is_not_reported_as_absent()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] =
            new FileCredentialStore(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "✗ The key of profile default is in the operating system keyring, which is not available in this session, so it was not removed.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("Run `kyberware logout` where the keyring is available", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing to remove", cli.Stdout, StringComparison.Ordinal);
        Assert.Equal(CliHarness.KeyPrefix, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
    }

    [Fact]
    public async Task Without_a_keyring_a_leftover_in_the_fallback_file_does_not_count_as_the_keyring_key()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, role: "owner", scopes: []);
        FileCredentialStore fallback = new(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = fallback;

        // An earlier `--credential-store file` sign-in left its key in the file; the profile's own key is
        // in the keyring of another session.
        await fallback.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "✗ The key of profile default is in the operating system keyring, which is not available in this session, so it was not removed.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("removed from", cli.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(fallback.PathFor(ProfileNames.Default)), "The leftover in the fallback file was kept.");
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        Assert.Equal("owner", profile.Role);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_profile_name_in_config_json_that_breaks_the_rule_is_reported_as_a_problem_of_the_file()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("home");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        string text = await File.ReadAllTextAsync(configFile, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(configFile, text.Replace("\"home\"", "\"Work\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("✗ The configuration file " + configFile + " is not valid:", cli.Stderr, StringComparison.Ordinal);
        Assert.True(cli.Store.Contains("home"));
    }

    [Fact]
    public async Task A_profile_without_a_key_is_not_an_error()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, withKey: false);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("nothing to remove", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_profile_ends_with_exit_code_3()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("logout", "--profile", "nope");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.True(cli.Store.Contains(ProfileNames.Default));
    }

    [Fact]
    public async Task Warns_when_KYBERWARE_API_KEY_stays_in_effect()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! KYBERWARE_API_KEY is still set", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_sign_in_is_revoked_at_the_identity_provider_and_removed_while_the_profile_keeps_its_settings()
    {
        using CliHarness cli = new();
        string access = OidcFixtures.AccessToken();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.OK, string.Empty);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Signed out of profile default: the sign-in was ended at the identity provider and removed from In-memory store. The"
                    + " profile keeps the server https://go.example.test.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        CapturedRequest revocation = Assert.Single(cli.Requests);
        Assert.Equal(OidcFixtures.RevocationEndpoint, revocation.Uri.AbsoluteUri);
        Assert.Equal(["token", "token_type_hint", "client_id"], OidcFixtures.FormNames(revocation.Body));
        Dictionary<string, string> form = OidcFixtures.Form(revocation.Body);
        SecretAssert.Same(OidcFixtures.RefreshToken, form["token"]);
        Assert.Equal("refresh_token", form["token_type_hint"]);
        Assert.Equal(OidcFixtures.ClientId, form["client_id"]);
        Assert.False(revocation.Headers.ContainsKey("Authorization"));
        Assert.Equal(0, cli.Store.Count);

        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Equal(ProfileSettings.OidcSignIn, profile.SignIn);
        Assert.Equal(CliHarness.Server, profile.Server);
        OidcSettings oidc = profile.Oidc!;
        Assert.Null(oidc.SessionId);
        Assert.Null(oidc.Account);
        Assert.Null(oidc.SignedInAt);
        Assert.Equal(OidcFixtures.Authority, oidc.Issuer);
        Assert.Equal(OidcFixtures.ClientId, oidc.ClientId);
        Assert.Equal(OidcFixtures.TokenEndpoint, oidc.TokenEndpoint);
        Assert.Equal(OidcFixtures.RevocationEndpoint, oidc.RevocationEndpoint);
        Assert.NotNull(oidc.Scopes);
        OidcFixtures.AssertNoTokenLeaked(cli, access, OidcFixtures.RefreshToken);
    }

    [Fact]
    public async Task Without_a_refresh_token_the_access_token_is_revoked()
    {
        using CliHarness cli = new();
        string access = OidcFixtures.AccessToken();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access, null, cli.Now.AddHours(1));
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.OK, string.Empty);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("logout"));

        Dictionary<string, string> form = OidcFixtures.Form(Assert.Single(cli.Requests).Body);
        SecretAssert.Same(access, form["token"]);
        Assert.Equal("access_token", form["token_type_hint"]);
    }

    [Fact]
    public async Task An_identity_provider_without_revocation_is_named_and_the_sign_in_is_removed()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            ProfileNames.Default,
            OidcFixtures.AccessToken(),
            OidcFixtures.RefreshToken,
            null,
            OidcFixtures.Settings(revocation: false));

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Signed out of profile default: the sign-in was removed from In-memory store. The profile keeps the server"
                    + " https://go.example.test.",
                "· " + OidcSignOut.NotOfferedNote,
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Requests);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task A_revocation_that_fails_is_a_warning_and_the_sign_in_is_removed()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null);
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.ServiceUnavailable, string.Empty);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! The identity provider could not end the sign-in: HTTP 503. Its session there ends on its own; sign out in the browser"
                    + " to end it sooner.",
            ],
            cli.StderrLines);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task Ctrl_C_during_the_revocation_still_removes_the_sign_in_and_exits_0()
    {
        using CancellationTokenSource cancellation = new();
        using CliHarness cli = new() { Cancellation = cancellation };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null);
        cli.AnswerWith(HttpMethod.Post, OidcFixtures.RevocationPath, _ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["! " + OidcSignOut.CancelledNote], cli.StderrLines);
        Assert.StartsWith("✓ Signed out of profile default: the sign-in was removed from", cli.StdoutLines[0], StringComparison.Ordinal);
        Assert.Equal(0, cli.Store.Count);
        Assert.Null((await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].Oidc!.SessionId);
    }

    [Fact]
    public async Task A_profile_without_a_stored_sign_in_has_nothing_to_remove()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access: null, refresh: null, expiresAt: null);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Profile default has no stored sign-in, so there was nothing to remove."], cli.StdoutLines);
        Assert.Empty(cli.Requests);
        Assert.Null((await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].Oidc!.SessionId);
    }

    [Fact]
    public async Task Another_sign_in_under_the_profile_name_is_left_in_place_and_not_revoked()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access: null, refresh: null, expiresAt: null);
        await new OidcSessionStore(cli.Store, ProfileNames.Default).WriteAsync(
            new OidcSession("fedcba9876543210", OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null),
            TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["· The In-memory store entry for profile default holds another sign-in" + WhyLeftInPlace, RemoveItByHand],
            cli.StdoutLines);
        Assert.Empty(cli.Requests);
        Assert.True(cli.Store.Contains("default.oidc"));
    }

    [Fact]
    public async Task A_sign_in_the_profile_never_recorded_is_left_in_place()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access: null, refresh: null, expiresAt: null, OidcFixtures.Settings(sessionId: null));
        await new OidcSessionStore(cli.Store, ProfileNames.Default).WriteAsync(
            new OidcSession(OidcFixtures.SessionId, OidcFixtures.AccessToken(), null, null),
            TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("logout");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "· There is no sign-in recorded for profile default, so nothing was removed.",
                "  The In-memory store entry for profile default holds another sign-in" + WhyLeftInPlace,
                RemoveItByHand,
            ],
            cli.StdoutLines);
        Assert.True(cli.Store.Contains("default.oidc"));
    }

    [Fact]
    public async Task A_sign_in_in_a_keyring_this_session_cannot_reach_is_not_removed()
    {
        using CliHarness cli = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = new FileCredentialStore(Path.Combine(cli.ScratchPath, "fallback"), isFallback: true);
        _ = await OidcFixtures.SeedSessionAsync(cli, "acme", access: null, refresh: null, expiresAt: null);

        int exit = await cli.RunAsync("logout", "--profile", "acme");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The sign-in of profile acme is in the operating system keyring, which is not available in this session, so it was not"
                    + " removed.",
                "  Run `kyberware logout --profile acme` where the keyring is available, for example in a desktop session.",
            ],
            cli.StderrLines);
        Assert.Equal(OidcFixtures.SessionId, (await cli.LoadConfigAsync()).Profiles["acme"].Oidc!.SessionId);
    }

    [Fact]
    public async Task All_counts_keys_and_sign_ins_and_prefixes_the_notes_of_the_identity_provider()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            "acme",
            OidcFixtures.AccessToken(),
            OidcFixtures.RefreshToken,
            null,
            OidcFixtures.Settings(revocation: false),
            current: false);
        _ = await OidcFixtures.SeedSessionAsync(cli, "beta", OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null, current: false);
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.OK, string.Empty);

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Signed out: removed the stored keys and sign-ins of 3 profiles.",
                "· Profile acme: the identity provider offers no way to end the sign-in from the CLI, so its session there ends on its"
                    + " own. Sign out in the browser to end it sooner.",
            ],
            cli.StdoutLines);
        Assert.Equal(0, cli.Store.Count);
        Assert.Single(cli.Requests);
    }

    [Theory]
    [InlineData(1, "✓ Signed out: removed the stored sign-in of 1 profile.")]
    [InlineData(2, "✓ Signed out: removed the stored sign-ins of 2 profiles.")]
    public async Task All_with_sign_ins_only_counts_them(int profiles, string summary)
    {
        using CliHarness cli = new();
        for (int number = 0; number < profiles; number++)
        {
            _ = await OidcFixtures.SeedSessionAsync(
                cli,
                "sso" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                OidcFixtures.AccessToken(),
                OidcFixtures.RefreshToken,
                null);
        }

        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.OK, string.Empty);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("logout", "--all"));

        Assert.Equal([summary], cli.StdoutLines);
    }

    [Fact]
    public async Task All_after_ctrl_c_during_a_revocation_reports_what_was_signed_out_and_ends_as_cancelled()
    {
        using CancellationTokenSource cancellation = new();
        using CliHarness cli = new() { Cancellation = cancellation };
        _ = await OidcFixtures.SeedSessionAsync(cli, "a", OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null);
        _ = await OidcFixtures.SeedSessionAsync(cli, "b", OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null, current: false);
        cli.AnswerWith(HttpMethod.Post, OidcFixtures.RevocationPath, _ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        int exit = await cli.RunAsync("logout", "--all");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✓ Signed out: removed the stored sign-in of 1 profile."], cli.StdoutLines);
        Assert.Equal(
            ["! Profile a: " + OidcText.LowerFirst(OidcSignOut.CancelledNote), "✗ The command was cancelled."],
            cli.StderrLines);
        CliConfig config = await cli.LoadConfigAsync();
        Assert.Null(config.Profiles["a"].Oidc!.SessionId);
        Assert.Equal(OidcFixtures.SessionId, config.Profiles["b"].Oidc!.SessionId);
        Assert.False(cli.Store.Contains("a.oidc"));
        Assert.True(cli.Store.Contains("b.oidc"));
        Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.RevocationPath));
    }

    [Fact]
    public async Task All_without_any_stored_credential_says_so()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, withKey: false);
        _ = await OidcFixtures.SeedSessionAsync(cli, "acme", access: null, refresh: null, expiresAt: null, current: false);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("logout", "--all"));

        Assert.Equal(["· No profile had a stored key or sign-in."], cli.StdoutLines);
    }

    /// <summary>
    /// Creates a profile as <c>KYBERWARE_API_KEY=… kyberware login --profile &lt;name&gt;</c> does: in the
    /// keyring, with the server, and without a recorded key prefix. Clears the output afterwards.
    /// </summary>
    internal static async Task SignInFromEnvironmentAsync(CliHarness cli, string name)
    {
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("login", "--server", CliHarness.Server, "--profile", name));
        cli.Variables.Remove(CliEnvironment.ApiKeyVariable);

        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[name];
        Assert.Equal(CredentialStoreFactory.KeyringKind, profile.CredentialStore);
        Assert.Null(profile.KeyPrefix);
        cli.ClearOutput();
        cli.Requests.Clear();
    }
}
