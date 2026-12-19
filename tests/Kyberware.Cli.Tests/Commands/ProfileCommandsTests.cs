using System.Text.Json;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Credentials;
using Kyberware.Cli.Tests.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Commands;

public sealed class ProfileCommandsTests
{
    [Fact]
    public async Task List_shows_every_profile_and_marks_the_current_one()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, current: false);
        await cli.SeedProfileAsync("staging", "https://staging.example.test");

        int exit = await cli.RunAsync("profile", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Contains("Name", lines[0], StringComparison.Ordinal);
        Assert.Contains("Server", lines[0], StringComparison.Ordinal);
        Assert.Contains("Workspace", lines[0], StringComparison.Ordinal);
        string staging = Assert.Single(lines, line => line.Contains("staging", StringComparison.Ordinal));
        string standard = Assert.Single(lines, line => line.Contains(CliHarness.Server, StringComparison.Ordinal));
        Assert.StartsWith("*", staging, StringComparison.Ordinal);
        Assert.False(standard.StartsWith('*'), "The profile that is not current is marked as current.");
        Assert.Contains("acme", staging, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task List_in_json_is_an_array_with_the_current_flag()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);

        int exit = await cli.RunAsync("profile", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement[] profiles = document.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, profiles.Length);
        Assert.Equal(ProfileNames.Default, profiles[0].GetProperty("name").GetString());
        Assert.True(profiles[0].GetProperty("current").GetBoolean());
        Assert.Equal("staging", profiles[1].GetProperty("name").GetString());
        Assert.False(profiles[1].GetProperty("current").GetBoolean());
        Assert.Equal("https://staging.example.test", profiles[1].GetProperty("server").GetString());
    }

    [Fact]
    public async Task List_without_profiles_says_how_to_create_one()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("profile", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("kyberware login", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Use_makes_a_profile_current()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);

        int exit = await cli.RunAsync("profile", "use", "staging");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("staging", (await cli.LoadConfigAsync()).CurrentProfile);
        Assert.StartsWith("✓ Profile staging is now the current profile", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Use_of_an_unknown_profile_ends_with_exit_code_3()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("profile", "use", "nope");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(ProfileNames.Default, (await cli.LoadConfigAsync()).CurrentProfile);
    }

    [Fact]
    public async Task Use_of_an_invalid_name_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("profile", "use", "Not Valid");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains(ProfileNames.Rule, cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Remove_with_yes_removes_the_profile_and_its_key()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);

        int exit = await cli.RunAsync("profile", "remove", "staging", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.Store.Contains("staging"));
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        Assert.Equal(["✓ Removed profile staging and its key in In-memory store."], cli.StdoutLines);
        CliConfig config = await cli.LoadConfigAsync();
        Assert.False(config.Profiles.ContainsKey("staging"));
        Assert.Equal(ProfileNames.Default, config.CurrentProfile);
    }

    [Fact]
    public async Task Remove_leaves_the_key_of_another_configuration_directory_under_the_same_name_alone()
    {
        using CliHarness cli = new();

        // Configuration directory B stored its key under profile ci; directory A's profile ci records none.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        await LogoutCommandTests.SignInFromEnvironmentAsync(cli, "ci");

        int exit = await cli.RunAsync("profile", "remove", "ci", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        Assert.False((await cli.LoadConfigAsync()).Profiles.ContainsKey("ci"));
        Assert.Equal(
            [
                "✓ Removed profile ci.",
                "· There is no key recorded for profile ci, so nothing was removed.",
                "  The In-memory store entry for profile ci holds a key (prefix EfGh5678)" + LogoutCommandTests.WhyLeftInPlace,
                LogoutCommandTests.RemoveItByHand,
            ],
            cli.StdoutLines[..4]);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Remove_clears_the_credentials_file_of_this_configuration_directory_whatever_key_it_holds()
    {
        using CliHarness cli = new();
        FileCredentialStore file = new(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName));
        cli.StoresByKind[CredentialStoreFactory.FileKind] = file;
        ConfigStore configStore = new(cli.CreateEnvironment());
        CliConfig seeded = await configStore.LoadAsync(TestContext.Current.CancellationToken);
        seeded.Profiles["ci"] = new ProfileSettings
        {
            Server = CliHarness.Server,
            CredentialStore = CredentialStoreFactory.FileKind,
            KeyPrefix = CliHarness.KeyPrefix,
        };
        await configStore.SaveAsync(seeded, TestContext.Current.CancellationToken);

        // The file lies under this configuration directory, so no other directory can have stored it.
        await file.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("profile", "remove", "ci", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(File.Exists(file.PathFor("ci")), "A key was left behind in the credentials file of a removed profile.");
        Assert.StartsWith("✓ Removed profile ci and its key in the credentials file.", cli.Stdout, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Remove_leaves_a_key_with_another_prefix_in_place()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("ci", "https://ci.example.test", current: false);

        // Another configuration directory has since signed in to its own profile ci.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("profile", "remove", "ci", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        Assert.False((await cli.LoadConfigAsync()).Profiles.ContainsKey("ci"));
        Assert.Equal(
            [
                "✓ Removed profile ci.",
                "· The In-memory store entry for profile ci holds a different key (prefix EfGh5678)" + LogoutCommandTests.WhyLeftInPlace,
                LogoutCommandTests.RemoveItByHand,
            ],
            cli.StdoutLines);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Removing_the_current_profile_leaves_no_current_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("production", "https://production.example.test", current: false);
        await cli.SeedProfileAsync("staging", "https://staging.example.test");

        int exit = await cli.RunAsync("profile", "remove", "staging", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Null((await cli.LoadConfigAsync()).CurrentProfile);
        Assert.Contains("No profile is current now", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("kyberware profile use", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_current_profile_names_the_default_profile_that_takes_over()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, current: false);
        await cli.SeedProfileAsync("staging", "https://staging.example.test");

        int exit = await cli.RunAsync("profile", "remove", "staging", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Null((await cli.LoadConfigAsync()).CurrentProfile);
        Assert.Contains("· Profile default is the current profile now.", cli.StdoutLines);
        Assert.DoesNotContain("No profile is current", cli.Stdout, StringComparison.Ordinal);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("profile", "list"));
        Assert.StartsWith("*", Assert.Single(cli.StdoutLines, line => line.Contains(CliHarness.Server, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_last_profile_says_how_to_sign_in_again()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("staging", "https://staging.example.test");

        int exit = await cli.RunAsync("profile", "remove", "staging", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("No profiles are left", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("kyberware login --server <url>", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Remove_without_yes_and_without_a_terminal_is_a_usage_error()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("profile", "remove", ProfileNames.Default);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--yes", cli.Stderr, StringComparison.Ordinal);
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        Assert.True((await cli.LoadConfigAsync()).Profiles.ContainsKey(ProfileNames.Default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_in_a_terminal_asks_first(bool answer)
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.Interactive = true;
        cli.Prompt.Confirmations.Enqueue(answer);

        int exit = await cli.RunAsync("profile", "remove", ProfileNames.Default);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.Prompt.Questions);
        Assert.Equal(!answer, cli.Store.Contains(ProfileNames.Default));
        Assert.Equal(!answer, (await cli.LoadConfigAsync()).Profiles.ContainsKey(ProfileNames.Default));
    }

    [Fact]
    public async Task Remove_without_a_keyring_keeps_a_profile_whose_key_is_in_the_keyring()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] =
            new FileCredentialStore(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);

        int exit = await cli.RunAsync("profile", "remove", ProfileNames.Default, "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("is in the operating system keyring, which is not available in this session", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("Run `kyberware profile remove default` where the keyring is available", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Removed profile", cli.Stdout, StringComparison.Ordinal);
        Assert.True((await cli.LoadConfigAsync()).Profiles.ContainsKey(ProfileNames.Default));
    }

    [Fact]
    public async Task Remove_without_a_keyring_keeps_the_profile_even_when_the_fallback_file_held_a_leftover()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        FileCredentialStore fallback = new(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = fallback;
        await fallback.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);

        int exit = await cli.RunAsync("profile", "remove", ProfileNames.Default, "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("is in the operating system keyring, which is not available in this session", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Removed profile", cli.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(fallback.PathFor(ProfileNames.Default)), "The leftover in the fallback file was kept.");
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Remove_of_an_unknown_profile_ends_with_exit_code_3()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("profile", "remove", "nope", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
    }

    [Fact]
    public async Task Use_warns_when_KYBERWARE_PROFILE_overrides_the_choice()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);
        cli.Variables[CliEnvironment.ProfileVariable] = ProfileNames.Default;

        int exit = await cli.RunAsync("profile", "use", "staging");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! KYBERWARE_PROFILE is set", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_names_how_each_profile_signs_in_without_reading_a_store()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("bare", withKey: false, current: false);
        _ = await OidcFixtures.SeedSessionAsync(cli, "sso", access: null, refresh: null, expiresAt: null, current: false);
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            "nameless",
            access: null,
            refresh: null,
            expiresAt: null,
            OidcFixtures.Settings(account: null),
            current: false);
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            "out",
            access: null,
            refresh: null,
            expiresAt: null,
            OidcFixtures.Settings(sessionId: null, account: null),
            current: false);
        cli.RequestedStoreKinds.Clear();

        int exit = await cli.RunAsync("profile", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Current,Name,Server,Workspace,Sign-in,Key prefix",
                ",bare,https://go.example.test,acme,signed out,",
                "*,default,https://go.example.test,acme,API key,AbCd1234",
                ",nameless,https://go.example.test,acme,single sign-on,",
                ",out,https://go.example.test,acme,signed out,",
                ",sso,https://go.example.test,acme,single sign-on (alice@example.com),",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.RequestedStoreKinds);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task List_in_json_names_the_sign_in_the_account_and_whether_it_is_signed_in()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = await OidcFixtures.SeedSessionAsync(cli, "sso", access: null, refresh: null, expiresAt: null, current: false);

        int exit = await cli.RunAsync("profile", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement[] profiles = document.RootElement.EnumerateArray().ToArray();
        Assert.Equal("api_key", profiles[0].GetProperty("sign_in").GetString());
        Assert.True(profiles[0].GetProperty("signed_in").GetBoolean());
        Assert.False(profiles[0].TryGetProperty("account", out _));
        Assert.Equal("oidc", profiles[1].GetProperty("sign_in").GetString());
        Assert.Equal(OidcFixtures.Account, profiles[1].GetProperty("account").GetString());
        Assert.True(profiles[1].GetProperty("signed_in").GetBoolean());
    }

    [Fact]
    public async Task Remove_of_a_sign_in_profile_asks_about_the_sign_in_revokes_it_and_removes_it()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = await OidcFixtures.SeedSessionAsync(cli, "sso", OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null, current: false);
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, System.Net.HttpStatusCode.OK, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("profile", "remove", "sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["Remove profile sso (https://go.example.test) and its stored sign-in?"], cli.Prompt.Questions);
        Assert.Equal(["✓ Removed profile sso and its sign-in in In-memory store."], cli.StdoutLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.RevocationPath));
        Assert.False(cli.Store.Contains("sso.oidc"));
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        Assert.False((await cli.LoadConfigAsync()).Profiles.ContainsKey("sso"));
    }

    [Fact]
    public async Task Remove_of_a_sign_in_profile_names_the_identity_provider_notes_and_the_next_current_profile()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            "sso",
            OidcFixtures.AccessToken(),
            OidcFixtures.RefreshToken,
            null,
            OidcFixtures.Settings(revocation: false));

        int exit = await cli.RunAsync("profile", "remove", "sso", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Removed profile sso and its sign-in in In-memory store.",
                "· " + OidcSignOut.NotOfferedNote,
                "· No profiles are left. Sign in with `kyberware login --server <url>`.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Remove_of_a_sign_in_profile_without_a_stored_sign_in_removes_the_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = await OidcFixtures.SeedSessionAsync(cli, "sso", access: null, refresh: null, expiresAt: null, current: false);

        int exit = await cli.RunAsync("profile", "remove", "sso", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["✓ Removed profile sso.", "· Profile sso has no stored sign-in, so there was nothing to remove."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Remove_of_a_sign_in_profile_in_a_keyring_out_of_reach_keeps_the_profile()
    {
        using CliHarness cli = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = new FileCredentialStore(Path.Combine(cli.ScratchPath, "fallback"), isFallback: true);
        _ = await OidcFixtures.SeedSessionAsync(cli, "sso", access: null, refresh: null, expiresAt: null);

        int exit = await cli.RunAsync("profile", "remove", "sso", "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The sign-in of profile sso is in the operating system keyring, which is not available in this session, so it was not"
                    + " removed.",
                "  Run `kyberware profile remove sso` where the keyring is available, for example in a desktop session.",
            ],
            cli.StderrLines);
        Assert.True((await cli.LoadConfigAsync()).Profiles.ContainsKey("sso"));
    }
}
