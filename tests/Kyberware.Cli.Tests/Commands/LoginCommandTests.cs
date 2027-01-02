using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Completion;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Credentials;
using Kyberware.Cli.Tests.Credentials.Oidc;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands;

public sealed class LoginCommandTests
{
    /// <summary>The access token of the single sign-on tests: for the server's audience, with the owner role.</summary>
    private static readonly string SsoAccess = OidcFixtures.AccessToken();

    /// <summary>The first line of the browser sign-in's steps.</summary>
    private const string BrowserStep =
        "· Sign in at login.example.com in the browser window that opens. If none opens, open this address on this computer:";

    /// <summary>The waiting line of the browser sign-in's steps.</summary>
    private const string WaitingStep = "· Waiting up to 5 minutes for the sign-in to finish in the browser. Press Ctrl+C to stop.";

    /// <summary>The success line of a sign-in to the harness's server.</summary>
    private const string SignedIn = "✓ Signed in to https://go.example.test · workspace Acme Corp (acme)";

    /// <summary>The hint for single sign-on without the terminals it needs.</summary>
    private const string ScriptHint =
        "  Scripts sign in with an API key: set KYBERWARE_API_KEY, or pipe a key to `kyberware login --with-token`.";

    /// <summary>The refusal of a browser sign-in without its terminals.</summary>
    private const string BrowserNeedsTerminal =
        "Single sign-on in a browser needs a terminal to show its steps and read your answer, and there is no terminal here.";

    /// <summary>The warning of a sign-in that went to the file fallback.</summary>
    private const string NoKeyringWarning =
        "! No operating system keyring is available, so the sign-in is kept in a file that only you can read.";

    /// <summary>The warning for a previous sign-in left in a keyring this session cannot reach.</summary>
    private const string PreviousSignInInKeyring =
        "! The previous sign-in of profile default is in the operating system keyring, which is not available in this session, so it was not removed.";

    /// <summary>The step by hand of <see cref="PreviousSignInInKeyring"/>.</summary>
    private const string PreviousSignInByHand =
        "  Remove the Kyberware entries default.oidc and default.oidc-1 to default.oidc-8 from the keyring by hand where it is available.";

    [Fact]
    public async Task A_key_on_standard_input_is_verified_stored_and_recorded_in_the_profile()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey + "\n";

        int exit = await cli.RunAsync("login", "--server", "https://go.example.test/", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("✓ Signed in to https://go.example.test · workspace Acme Corp (acme)", cli.StdoutLines[0]);
        Assert.Contains(cli.StdoutLines, line => line.Contains("is stored in In-memory store", StringComparison.Ordinal));

        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync("default", TestContext.Current.CancellationToken));
        Assert.Equal(new[] { CredentialStoreFactory.KeyringKind }, cli.RequestedStoreKinds);

        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal("default", config.CurrentProfile);
        ProfileSettings profile = Assert.Single(config.Profiles).Value;
        Assert.Equal(CliHarness.Server, profile.Server);
        Assert.Equal(CredentialStoreFactory.KeyringKind, profile.CredentialStore);
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        Assert.Equal("owner", profile.Role);
        Assert.Empty(profile.Scopes!);
        Assert.Equal("acme", profile.WorkspaceSlug);

        Assert.Equal(
            new[] { AuthCommands.TenantPath, AuthCommands.ApiKeysPath },
            cli.Requests.Select(request => request.Uri.AbsolutePath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        Assert.DoesNotContain(CliHarness.SecretPart, await File.ReadAllTextAsync(
            Path.Combine(cli.CreateEnvironment().ConfigDirectory, ConfigStore.FileName),
            TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kyberware_AbCd1234")]
    [InlineData("kyberware_AbCd12_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg")]
    [InlineData("kyberware_AbCd1234_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefgh")]
    [InlineData("kyberware_AbCd1234_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdef-")]
    [InlineData("_AbCd1234_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg")]
    [InlineData("not a key at all")]
    public async Task A_key_of_the_wrong_shape_is_refused_without_calling_the_server(string key)
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.StandardInput = key;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("not a Kyberware API key", cli.Stderr, StringComparison.Ordinal);
        Assert.False(cli.Stderr.Contains(key, StringComparison.Ordinal), "The refused key is repeated in the error.");
        Assert.Empty(cli.Requests);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_key_the_server_refuses_ends_with_exit_code_4_and_nothing_is_saved()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.StartsWith("✗ " + AuthCommands.KeyRefused, cli.Stderr, StringComparison.Ordinal);
        Assert.Single(cli.Requests);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
        cli.AssertNoSecretLeaked();
    }

    /// <summary>When a network used up its checks of keys, nobody checked this key, and it can be correct.</summary>
    [Fact]
    public async Task A_key_that_the_server_cannot_check_now_is_not_called_wrong()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            AuthCommands.TenantPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromMinutes(1)));
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The server's rate limit was reached. Try again in 60 seconds.", cli.Stderr.Trim());
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Verbose_output_names_the_request_and_the_trace_id_but_never_the_key()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains("GET /api/v1/tenants/me → 401", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("Trace ID: 00-trace", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_is_used_and_not_stored()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(0, cli.Store.Count);
        Assert.Contains("KYBERWARE_API_KEY and was not stored", cli.Stdout, StringComparison.Ordinal);

        CliConfig config = await cli.LoadConfigAsync();
        ProfileSettings profile = config.Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.Server, profile.Server);
        Assert.Null(profile.KeyPrefix);
        Assert.Null(profile.Role);
        Assert.Null(profile.Scopes);
        Assert.Equal("acme", profile.WorkspaceSlug);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_for_the_same_server_leaves_the_stored_key_and_what_the_profile_records_about_it()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, role: "owner", scopes: ["links:read"]);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login");

        Assert.Equal(ExitCodes.Success, exit);
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        Assert.Equal("owner", profile.Role);
        Assert.Equal(new[] { "links:read" }, profile.Scopes);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));

        cli.Variables.Remove(CliEnvironment.ApiKeyVariable);
        cli.Requests.Clear();
        cli.AnswerKeys("owner");
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_for_another_server_drops_the_key_stored_for_the_old_one()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test");
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.Store.Contains(ProfileNames.Default));
        Assert.Contains(
            "! Profile default now points at https://go.example.test, so the key it had stored for https://a.example.test was removed.",
            cli.Stderr,
            StringComparison.Ordinal);
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Equal(CliHarness.Server, profile.Server);
        Assert.Null(profile.KeyPrefix);

        // Without the variable nothing may send the old server's key to the new one.
        cli.Variables.Remove(CliEnvironment.ApiKeyVariable);
        cli.Requests.Clear();
        int whoami = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, whoami);
        Assert.False(cli.AnyRequestCarried(CliHarness.SecretPart), "The key stored for the old server was sent to the new one.");
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_for_a_new_profile_leaves_a_key_it_never_recorded_alone()
    {
        using CliHarness cli = new();

        // Keyring entries are named after the profile only: this one may belong to another
        // configuration directory of the same user.
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("was removed", cli.Stderr, StringComparison.Ordinal);

        // The profile records no prefix, so the key it did not record is never sent.
        cli.Variables.Remove(CliEnvironment.ApiKeyVariable);
        cli.Requests.Clear();
        Assert.Equal(ExitCodes.Unauthorized, await cli.RunAsync("whoami"));
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_moving_a_profile_removes_only_the_key_it_recorded_from_the_store_it_used()
    {
        using CliHarness cli = new();
        await WriteProfileAsync(cli, ProfileNames.Default, "https://a.example.test", CredentialStoreFactory.FileKind, CliHarness.KeyPrefix);
        await cli.FileStore.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--credential-store", "keyring");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.FileStore.Contains(ProfileNames.Default), "The key the profile recorded stays bound to the old server.");
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Contains("so the key it had stored for https://a.example.test was removed.", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_moving_a_profile_leaves_a_key_with_another_prefix_alone()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test");

        // A sign-in from another configuration directory replaced the key under the same name.
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Null((await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
    }

    [Fact]
    public async Task A_failed_configuration_write_gives_the_store_back_the_key_it_held()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        string configText = await File.ReadAllTextAsync(configFile, TestContext.Current.CancellationToken);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            // config.json becomes a directory, so writing it fails after the key is stored.
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.StandardInput = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("Cannot write the configuration file", cli.Stderr, StringComparison.Ordinal);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));

        // Once config.json can be read again, the profile works as it did before the failed sign-in.
        Directory.Delete(configFile);
        await File.WriteAllTextAsync(configFile, configText, TestContext.Current.CancellationToken);
        cli.Requests.Clear();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_failed_configuration_write_removes_the_key_just_stored_when_there_was_none()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test", withKey: false);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.StandardInput = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.False(cli.Store.Contains(ProfileNames.Default), "The new key stays bound to the old server.");
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_failed_configuration_write_keeps_the_key_KYBERWARE_API_KEY_would_have_replaced()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test");
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Usage, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("was removed", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_previous_store_that_cannot_remove_the_key_is_named_in_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        FailingDeleteCredentialStore keyring = new();
        await keyring.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--credential-store", "file", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(cli.FileStore.Contains(ProfileNames.Default));
        Assert.Contains(
            "! The previous key of profile default could not be removed from Test keyring, so it is still stored there. "
                + FailingDeleteCredentialStore.FailureMessage,
            cli.Stderr,
            StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_a_keyring_a_previous_key_in_the_keyring_is_named_as_left_there()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        UseFileFallback(cli);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.Contains(
            "! The previous key of profile default is in the operating system keyring, which is not available in this session, so it was not removed.",
            cli.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_file_with_a_byte_order_mark_is_read()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = "﻿" + CliHarness.ApiKey + "\r\n";

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task A_web_page_at_the_address_is_named_as_the_problem()
    {
        using CliHarness cli = new();
        cli.AnswerText(AuthCommands.TenantPath, HttpStatusCode.OK, "<!doctype html><title>Welcome</title>", "text/html");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains(
            "✗ The server at https://go.example.test does not answer like a Kyberware server: GET /api/v1/tenants/me returned text/html instead of JSON.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("Check the server address", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("version", cli.Stderr, StringComparison.Ordinal);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_server_address_given_as_an_argument_points_to_the_server_option()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("login", "go.example.com");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("✗ `kyberware login` takes no arguments.", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("--server <url>", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("API key as an argument", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("go.example.com", cli.Stderr.Replace("https://go.example.com", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task With_token_on_a_terminal_is_refused_before_reading_anything()
    {
        using CliHarness cli = new();
        cli.Interactive = true;
        cli.AnswerTenant();
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("standard input is a terminal", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("kyberware login --with-token < key.txt", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
        Assert.Equal(0, cli.Store.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task An_address_that_is_not_a_Kyberware_server_is_named_as_the_problem(HttpStatusCode status)
    {
        // For example the address of an edge node: it answers this path with 404 and without a body.
        using CliHarness cli = new() { ServerNamesItsApi = false };
        cli.AnswerWith(HttpMethod.Get, AuthCommands.TenantPath, _ => new HttpResponseMessage(status));
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains(
            "✗ The server at https://go.example.test does not answer like a Kyberware server: GET /api/v1/tenants/me returned HTTP "
                + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("Check the server address", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("identifier", cli.Stderr, StringComparison.Ordinal);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_key_for_a_server_that_is_too_old_is_not_stored()
    {
        using CliHarness cli = new() { ServerNamesItsApi = false };
        cli.AnswerTenant();
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ " + KyberwareApiClient.OldServer, cli.StderrLines);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Csv_output_has_fixed_columns_with_display_labels_and_raw_values()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerKeys("owner", "links:read", "links:write");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "Profile,Server,Workspace,Key prefix,Role,Scopes,Credential,Stored,Current,Sign-in,Account,Identity provider\r\n"
                + "default,https://go.example.test,acme,AbCd1234,owner,links:read links:write,In-memory store,true,true,api_key,,\r\n",
            cli.Stdout);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Csv_output_keeps_its_columns_when_role_and_workspace_are_not_visible()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Forbidden);
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "Profile,Server,Workspace,Key prefix,Role,Scopes,Credential,Stored,Current,Sign-in,Account,Identity provider\r\n"
                + "default,https://go.example.test,,AbCd1234,,,KYBERWARE_API_KEY,false,true,api_key,,\r\n",
            cli.Stdout);
    }

    [Fact]
    public async Task Without_a_keyring_the_key_goes_to_the_file_store_with_a_warning()
    {
        using CliHarness cli = new();
        string directory = UseFileFallback(cli);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! No operating system keyring is available", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains(
            "· Key AbCd1234 is stored in the credentials file " + Path.Combine(directory, ProfileNames.Default) + " for profile default.",
            cli.StdoutLines);
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.True(File.Exists(Path.Combine(directory, ProfileNames.Default)));

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Equal("credentials file", cli.DetailValue("Credential"));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_a_keyring_a_profile_recorded_as_keyring_keeps_the_file_just_written()
    {
        using CliHarness cli = new();
        string directory = UseFileFallback(cli);
        await cli.SeedProfileAsync(ProfileNames.Default, withKey: false);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(File.Exists(Path.Combine(directory, ProfileNames.Default)), "The fallback file was removed right after it was written.");
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
    }

    [Fact]
    public async Task Credential_store_file_moves_the_key_out_of_the_keyring()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--credential-store", "file", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.Store.Contains(ProfileNames.Default));
        Assert.True(cli.FileStore.Contains(ProfileNames.Default));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
    }

    [Fact]
    public async Task Credential_store_file_leaves_the_keyring_key_of_another_configuration_directory_alone()
    {
        using CliHarness cli = new();

        // Configuration directory B stored its key under profile ci; directory A's profile ci records none.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        await LogoutCommandTests.SignInFromEnvironmentAsync(cli, "ci");
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--profile", "ci", "--credential-store", "file", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.FileStore.ReadAsync("ci", TestContext.Current.CancellationToken));
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        string[] note =
        [
            "· Profile ci had no key recorded before this sign-in.",
            "  The In-memory store entry for profile ci holds a key (prefix EfGh5678)" + LogoutCommandTests.WhyLeftInPlace,
            LogoutCommandTests.RemoveItByHand,
        ];
        Assert.Equal(note, cli.StdoutLines[..3]);
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles["ci"];
        Assert.Equal(CredentialStoreFactory.FileKind, profile.CredentialStore);
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Credential_store_file_leaves_a_keyring_key_with_another_prefix_in_place()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("ci");

        // Another configuration directory has since signed in to its own profile ci.
        await cli.Store.SaveAsync("ci", CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--profile", "ci", "--credential-store", "file", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.FileStore.ReadAsync("ci", TestContext.Current.CancellationToken));
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync("ci", TestContext.Current.CancellationToken));
        string[] note =
        [
            "· The In-memory store entry for profile ci holds a different key (prefix EfGh5678)" + LogoutCommandTests.WhyLeftInPlace,
            LogoutCommandTests.RemoveItByHand,
        ];
        Assert.Equal(note, cli.StdoutLines[..2]);
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles["ci"].CredentialStore);
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_configuration_write_leaves_a_key_another_directory_stored_meanwhile(bool heldAKey)
    {
        const string EarlierKey = "kyberware_IjKl9012_" + "QRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456";
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test", withKey: false);
        OverwrittenCredentialStore keyring = new();
        if (heldAKey)
        {
            await keyring.SaveAsync(ProfileNames.Default, EarlierKey, TestContext.Current.CancellationToken);
        }

        // Another configuration directory signs in to its own profile default right after this one
        // stored its key, so the entry no longer holds the key this sign-in would clean up.
        keyring.NextOverwrite = CliHarness.ApiKey;
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.StandardInput = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        SecretAssert.Same(CliHarness.ApiKey, await keyring.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replaces_a_keyring_key_the_profile_never_recorded_and_names_its_prefix(bool profileExists)
    {
        using CliHarness cli = new();
        if (profileExists)
        {
            // The profile recorded its own key, but another configuration directory has since stored its key under the same name.
            await cli.SeedProfileAsync(ProfileNames.Default);
        }

        // Without a profile, this is a fresh configuration directory: the entry belongs to another one,
        // or was left behind by a configuration that was deleted. Signing in asks for this key under this
        // name, so it replaces the entry, without a question and with a warning.
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Contains(
            "! The In-memory store entry for profile default held another key (prefix EfGh5678), which was replaced.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.Equal(CliHarness.KeyPrefix, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Replaces_another_credential_in_a_terminal_without_asking_and_never_shows_it()
    {
        const string Credential = "legacy-credential-value";
        using CliHarness cli = new();
        await cli.Store.SaveAsync(ProfileNames.Default, Credential, TestContext.Current.CancellationToken);
        cli.Interactive = true;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(cli.Prompt.Questions, question => question.Contains("Replace", StringComparison.Ordinal));
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Contains(
            "! The In-memory store entry for profile default held another credential, which was replaced.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Credential, cli.Stdout + cli.Stderr + string.Join('\n', cli.Prompt.Questions), StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Replaces_the_key_the_profile_recorded_without_asking()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.StandardInput = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Equal(CliHarness.OtherKeyPrefix, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
        Assert.DoesNotContain("replaced", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Stores_the_very_key_an_entry_already_holds_without_asking()
    {
        using CliHarness cli = new();

        // Another configuration directory signed in with the same key: storing it again loses nothing.
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("replaced", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_configuration_write_gives_back_another_key_even_when_the_profile_already_described_the_new_one()
    {
        using CliHarness cli = new();

        // The profile records this very key, but another configuration directory has since stored its own key under the name.
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        SecretAssert.Same(CliHarness.OtherApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_failed_configuration_write_names_a_key_it_could_not_take_back_out()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, server: "https://a.example.test", withKey: false);
        FailingDeleteCredentialStore keyring = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });
        cli.StandardInput = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        string[] warning =
        [
            "! The key this sign-in stored for profile default may still be in Test keyring.",
            "  Remove the Kyberware entry of profile default from Test keyring by hand if it still holds key EfGh5678.",
        ];
        Assert.Equal(warning, cli.StderrLines[..2]);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_stale_key_that_cannot_be_removed_is_named_with_the_step_by_hand()
    {
        using CliHarness cli = new();
        FailingDeleteCredentialStore keyring = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        await WriteProfileAsync(cli, ProfileNames.Default, "https://a.example.test", CredentialStoreFactory.KeyringKind, CliHarness.KeyPrefix);
        await keyring.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        string[] warning =
        [
            "! Profile default now points at https://go.example.test, but the key it had stored for https://a.example.test could not be removed. "
                + FailingDeleteCredentialStore.FailureMessage,
            "  Remove the Kyberware entry of profile default from Test keyring by hand if it still holds key AbCd1234.",
        ];
        Assert.Equal(warning, cli.StderrLines[..2]);

        // The profile no longer records the key, so a later logout cannot show it is the profile's and leaves it.
        cli.Variables.Remove(CliEnvironment.ApiKeyVariable);
        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("logout"));
        SecretAssert.Same(CliHarness.ApiKey, await keyring.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Equal(
            [
                "· There is no key recorded for profile default, so nothing was removed.",
                "  The Test keyring entry for profile default holds a key (prefix AbCd1234)" + LogoutCommandTests.WhyLeftInPlace,
                LogoutCommandTests.RemoveItByHand,
            ],
            cli.StdoutLines);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Ctrl_C_while_removing_a_stale_key_reports_the_completed_sign_in_and_the_step_by_hand()
    {
        using CliHarness cli = new();
        using CancellationTokenSource ctrlC = new();
        CancellingCredentialStore keyring = new() { CancelOnRead = ctrlC };
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        cli.Cancellation = ctrlC;
        await WriteProfileAsync(cli, ProfileNames.Default, "https://a.example.test", CredentialStoreFactory.KeyringKind, CliHarness.KeyPrefix);
        await keyring.Inner.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.True(ctrlC.IsCancellationRequested);
        Assert.Equal(ExitCodes.Success, exit);
        Assert.StartsWith("✓ Signed in to https://go.example.test", cli.Stdout, StringComparison.Ordinal);
        string[] warning =
        [
            "! Profile default now points at https://go.example.test, but the key it had stored for https://a.example.test "
                + "was not removed, because the command was cancelled.",
            "  Remove the Kyberware entry of profile default from Test keyring by hand if it still holds key AbCd1234.",
        ];
        Assert.Equal(warning, cli.StderrLines[..2]);
        Assert.DoesNotContain("✗ The command was cancelled.", cli.Stderr, StringComparison.Ordinal);
        Assert.Equal(CliHarness.Server, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].Server);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Ctrl_C_while_cleaning_up_the_previous_store_reports_the_completed_sign_in_and_the_step_by_hand()
    {
        using CliHarness cli = new();
        using CancellationTokenSource ctrlC = new();
        CancellingCredentialStore keyring = new();
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = keyring;
        cli.Cancellation = ctrlC;
        await WriteProfileAsync(cli, ProfileNames.Default, CliHarness.Server, CredentialStoreFactory.KeyringKind, CliHarness.KeyPrefix);
        await keyring.Inner.SaveAsync(ProfileNames.Default, CliHarness.ApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        // The keyring is first read when the old store is cleaned up, after config.json names the file store.
        keyring.CancelOnRead = ctrlC;
        int exit = await cli.RunAsync("login", "--credential-store", "file", "--with-token");

        Assert.True(ctrlC.IsCancellationRequested);
        Assert.Equal(ExitCodes.Success, exit);
        string[] warning =
        [
            "! The previous key of profile default was not removed from Test keyring, because the command was cancelled.",
            "  Remove the Kyberware entry of profile default from Test keyring by hand if it still holds key AbCd1234.",
        ];
        Assert.Equal(warning, cli.StderrLines[..2]);
        Assert.DoesNotContain("✗ The command was cancelled.", cli.Stderr, StringComparison.Ordinal);
        Assert.True(cli.FileStore.Contains(ProfileNames.Default));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_key_given_as_an_argument_is_refused_without_repeating_it()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("does not take the API key as an argument", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
        Assert.Equal(0, cli.Store.Count);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Without_a_key_and_without_a_terminal_login_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--with-token", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_a_server_and_without_a_terminal_login_is_a_usage_error()
    {
        using CliHarness cli = new();
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--server", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task In_a_terminal_login_asks_for_the_server_and_for_the_key_without_echo()
    {
        using CliHarness cli = new();
        cli.Interactive = true;
        cli.AnswerTenant();
        cli.AnswerKeys("admin", "links:read");
        cli.Prompt.Answers.Enqueue("go.example.test");
        cli.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = await cli.RunAsync("login");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.Prompt.Questions.Count);
        Assert.Single(cli.Prompt.SecretQuestions);
        Assert.True(cli.Store.Contains(ProfileNames.Default));
        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(CliHarness.Server, config.Profiles[ProfileNames.Default].Server);
        Assert.Equal(new[] { "links:read" }, config.Profiles[ProfileNames.Default].Scopes);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task In_a_terminal_a_server_that_is_too_old_is_named_before_the_key_is_asked_for()
    {
        using CliHarness cli = new() { Interactive = true, ServerNamesItsApi = false };
        cli.Answer("/api/v1/auth/config", HttpStatusCode.OK, """{"oidc_enabled":false,"scopes":[]}""");
        cli.Prompt.Answers.Enqueue("go.example.test");

        int exit = await cli.RunAsync("login");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ " + KyberwareApiClient.OldServer, cli.StderrLines);
        Assert.Empty(cli.Prompt.SecretQuestions);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task Signing_in_with_profile_keeps_the_current_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("editor");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", "https://staging.example.test", "--profile", "staging", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(ProfileNames.Default, config.CurrentProfile);
        Assert.Equal("https://staging.example.test", config.Profiles["staging"].Server);
        Assert.True(cli.Store.Contains("staging"));
        Assert.Contains("profile use staging", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_in_with_profile_keeps_the_default_profile_current_when_no_current_profile_is_recorded()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, current: false);
        cli.AnswerTenant();
        cli.AnswerKeys("editor");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", "https://staging.example.test", "--profile", "staging", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Null((await cli.LoadConfigAsync()).CurrentProfile);
        Assert.Contains(
            "· Profile default stays the current profile. Use --profile staging or `kyberware profile use staging` to work with this one.",
            cli.StdoutLines);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("profile", "list"));
        Assert.StartsWith("*", Assert.Single(cli.StdoutLines, line => line.Contains(CliHarness.Server, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_in_with_KYBERWARE_PROFILE_keeps_the_current_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("editor");
        cli.Variables[CliEnvironment.ProfileVariable] = "ci";
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", "https://ci.example.test", "--with-token", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(ProfileNames.Default, config.CurrentProfile);
        Assert.Equal("https://ci.example.test", config.Profiles["ci"].Server);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal("ci", document.RootElement.GetProperty("profile").GetString());
        Assert.False(document.RootElement.GetProperty("current").GetBoolean());
    }

    [Fact]
    public async Task Json_output_prints_an_object_and_no_status_lines()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerKeys("owner", "links:read", "links:write");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement root = document.RootElement;
        Assert.Equal("default", root.GetProperty("profile").GetString());
        Assert.Equal(CliHarness.Server, root.GetProperty("server").GetString());
        Assert.Equal("acme", root.GetProperty("workspace").GetProperty("slug").GetString());
        Assert.Equal(CliHarness.KeyPrefix, root.GetProperty("key_prefix").GetString());
        Assert.Equal("owner", root.GetProperty("role").GetString());
        Assert.Equal(2, root.GetProperty("scopes").GetArrayLength());
        Assert.True(root.GetProperty("credential_stored").GetBoolean());
        Assert.True(root.GetProperty("current").GetBoolean());
        Assert.Equal("api_key", root.GetProperty("sign_in").GetString());
        Assert.False(root.TryGetProperty("renews", out _));
        Assert.False(root.TryGetProperty("account", out _));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task An_http_address_to_another_host_is_warned_about()
    {
        using CliHarness cli = new();
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", "http://go.example.test", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! The server address uses http", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_lists_the_sign_in_options_in_order_and_first_sentences_fit_a_completion_menu()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("login", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        int[] positions = new[] { "--with-token", "--sso", "--no-browser", "--device", "--port <port>", "--credential-store" }
            .Select(option => cli.Stdout.IndexOf("  " + option, StringComparison.Ordinal))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(positions.Order(), positions);
        foreach (string text in new[]
        {
            AuthCommands.LoginDescription,
            AuthCommands.LogoutDescription,
            AuthCommands.WhoamiDescription,
            ProfileCommands.RemoveDescription,
            AuthCommands.SsoDescription,
            AuthCommands.NoBrowserDescription,
            AuthCommands.DeviceDescription,
            AuthCommands.PortDescription,
            AuthCommands.CredentialStoreDescription,
        })
        {
            string? menu = CompletionProtocol.Describe(text);
            Assert.NotNull(menu);
            Assert.False(menu.EndsWith("...", StringComparison.Ordinal), "A first sentence is longer than 80 characters: " + menu);
        }
    }

    [Theory]
    [InlineData("Use either --with-token or --sso, not both.", new[] { "--with-token", "--sso" })]
    [InlineData("Use either --with-token or --no-browser, not both.", new[] { "--with-token", "--device", "--no-browser" })]
    [InlineData("Use either --with-token or --port, not both.", new[] { "--with-token", "--port", "8400" })]
    [InlineData("Use either --device or --no-browser, not both.", new[] { "--device", "--no-browser" })]
    [InlineData("Use either --device or --port, not both.", new[] { "--device", "--port", "8400" })]
    [InlineData("--port must be between 1024 and 65535.", new[] { "--port", "1023" })]
    [InlineData("--port must be between 1024 and 65535.", new[] { "--sso", "--port", "65536" })]
    public async Task Sign_in_options_that_exclude_each_other_are_usage_errors_before_anything_is_read(string message, string[] options)
    {
        using CliHarness cli = new() { Interactive = true };

        int exit = await cli.RunAsync(["login", "--server", CliHarness.Server, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Single_sign_on_in_a_browser_needs_standard_input_to_be_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true, InputRedirected = true };

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + BrowserNeedsTerminal, ScriptHint], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Single_sign_on_in_the_table_format_needs_standard_output_to_be_a_terminal()
    {
        using TerminalRun run = new(inputRedirected: false, outputRedirected: true, errorRedirected: false);

        int exit = await run.RunAsync("login", "--server", CliHarness.Server, "--no-browser");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains(BrowserNeedsTerminal, run.Stderr, StringComparison.Ordinal);
        Assert.Empty(run.Requests);
    }

    [Theory]
    [InlineData("--sso", BrowserNeedsTerminal)]
    [InlineData("--device", "Single sign-on needs a terminal to show its steps, and there is no terminal here.")]
    public async Task In_json_the_steps_need_standard_error_to_be_a_terminal(string option, string message)
    {
        using TerminalRun run = new(inputRedirected: false, outputRedirected: false, errorRedirected: true);

        int exit = await run.RunAsync("login", "--server", CliHarness.Server, option, "--json");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains(message, run.Stderr, StringComparison.Ordinal);
        Assert.Empty(run.Requests);
    }

    [Fact]
    public async Task Json_with_standard_output_redirected_shows_the_steps_and_the_paste_question_on_standard_error()
    {
        using TerminalRun run = new(inputRedirected: false, outputRedirected: true, errorRedirected: false);
        run.Answer(OidcConstants.AuthConfigPath, _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.AuthConfigJson()));
        run.Answer(OidcFixtures.DiscoveryPath, _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.Discovery().ToJsonString()));
        run.Answer(OidcFixtures.TokenPath, _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(SsoAccess)));
        run.Answer(AuthCommands.TenantPath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, CliHarness.TenantJson));
        run.Browser.OnOpen = address =>
        {
            run.Browser.Available = false;
            run.Prompt.Answers.Enqueue(PastedAnswer(address));
        };

        int exit = await run.RunAsync("login", "--server", CliHarness.Server, "--sso", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(run.Stdout);
        Assert.Equal("oidc", document.RootElement.GetProperty("sign_in").GetString());
        Assert.Equal([BrowserSignIn.PasteQuestion], run.Prompt.Questions);
        Assert.Equal([ScriptedPrompt.StandardError], run.Prompt.QuestionStreams);
        Assert.Contains(BrowserStep, run.Stderr, StringComparison.Ordinal);
        Assert.Contains("  Address  https://login.example.com/realms/kyberware/", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("· No browser could be opened here.", run.Stderr, StringComparison.Ordinal);
        Assert.True(run.Store.Contains("default.oidc"));
    }

    [Fact]
    public async Task A_browser_sign_in_is_verified_stored_and_recorded_without_a_token_in_any_output()
    {
        using CliHarness cli = new() { Interactive = true };
        LoopbackCallback browser = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Uri address = Assert.Single(cli.Browser.Opened);
        Assert.Equal(OidcFixtures.Host, address.Host);
        Assert.Equal(OidcFixtures.AuthorizationPath, address.AbsolutePath);
        Assert.Equal(
            ["response_type", "client_id", "redirect_uri", "scope", "state", "code_challenge", "code_challenge_method", "nonce", "audience"],
            OidcFixtures.Query(address).Select(parameter => parameter.Key));
        Assert.Equal("code", browser.Parameters["response_type"]);
        Assert.Equal(OidcFixtures.ClientId, browser.Parameters["client_id"]);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/callback$", browser.Parameters["redirect_uri"]);
        Assert.Equal("openid profile email offline_access", browser.Parameters["scope"]);
        Assert.Equal("S256", browser.Parameters["code_challenge_method"]);
        Assert.Equal(OidcFixtures.Audience, browser.Parameters["audience"]);
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains(LoopbackRedirectListener.SuccessText, browser.Page, StringComparison.Ordinal);

        CapturedRequest token = Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath));
        Assert.Equal(OidcFixtures.Host, token.Uri.Host);
        Assert.Equal(["grant_type", "code", "redirect_uri", "client_id", "code_verifier"], OidcFixtures.FormNames(token.Body));
        Dictionary<string, string> form = OidcFixtures.Form(token.Body);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal(OidcFixtures.Code, form["code"]);
        Assert.Equal(browser.Parameters["redirect_uri"], form["redirect_uri"]);
        Assert.Equal(browser.Parameters["code_challenge"], Pkce.ChallengeOf(form["code_verifier"]));
        Assert.All(
            cli.Requests.Where(request => request.Uri.Host == OidcFixtures.Host || request.Uri.AbsolutePath == OidcConstants.AuthConfigPath),
            request => Assert.False(request.Headers.ContainsKey("Authorization")));
        CapturedRequest tenant = Assert.Single(cli.RequestsTo(HttpMethod.Get, AuthCommands.TenantPath));
        bool bearer = string.Equals("Bearer " + SsoAccess, tenant.Headers["Authorization"], StringComparison.Ordinal);
        Assert.True(bearer, "The workspace was not read with the access token of the sign-in.");

        OidcSession session = (await new OidcSessionStore(cli.Store, ProfileNames.Default).ReadAsync(TestContext.Current.CancellationToken)).Session!;
        SecretAssert.Same(SsoAccess, session.AccessToken);
        SecretAssert.Same(OidcFixtures.RefreshToken, session.RefreshToken);
        Assert.Equal(cli.Now.AddSeconds(300), session.ExpiresAt);
        Assert.False(cli.Store.Contains(ProfileNames.Default));

        CliConfig config = await cli.LoadConfigAsync();
        Assert.Equal(ProfileNames.Default, config.CurrentProfile);
        ProfileSettings profile = config.Profiles[ProfileNames.Default];
        Assert.Equal(ProfileSettings.OidcSignIn, profile.SignIn);
        Assert.Equal(CredentialStoreFactory.KeyringKind, profile.CredentialStore);
        Assert.Equal("acme", profile.WorkspaceSlug);
        Assert.Null(profile.KeyPrefix);
        Assert.Null(profile.Role);
        OidcSettings oidc = profile.Oidc!;
        Assert.Equal(OidcFixtures.Authority, oidc.Issuer);
        Assert.Equal(OidcFixtures.ClientId, oidc.ClientId);
        Assert.Equal(OidcFixtures.Audience, oidc.Audience);
        Assert.Equal(["openid", "profile", "email", "offline_access"], oidc.Scopes!);
        Assert.Equal(OidcFixtures.TokenEndpoint, oidc.TokenEndpoint);
        Assert.Equal(OidcFixtures.RevocationEndpoint, oidc.RevocationEndpoint);
        Assert.Null(oidc.RedirectPort);
        Assert.Equal(session.SessionId, oidc.SessionId);
        Assert.Equal(OidcFixtures.Account, oidc.Account);
        Assert.Equal(cli.Now, oidc.SignedInAt);

        Assert.Equal(5, cli.StdoutLines.Length);
        Assert.Equal(BrowserStep, cli.StdoutLines[0]);
        Assert.StartsWith("  Address  " + address.AbsoluteUri[..40], cli.StdoutLines[1], StringComparison.Ordinal);
        Assert.Equal(WaitingStep, cli.StdoutLines[2]);
        Assert.Equal(SignedIn, cli.StdoutLines[3]);
        Assert.Equal("· The sign-in of alice@example.com is stored in In-memory store for profile default.", cli.StdoutLines[4]);
        Assert.Empty(cli.Stderr);
        OidcFixtures.AssertNoTokenLeaked(
            cli,
            SsoAccess,
            OidcFixtures.RefreshToken,
            OidcFixtures.IdToken(browser.Nonce),
            OidcFixtures.Code,
            form["code_verifier"]);
    }

    [Fact]
    public async Task Json_writes_the_steps_to_standard_error_and_the_result_to_standard_output()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(
            ["profile", "server", "workspace", "role", "sign_in", "account", "issuer", "credential_source", "credential_stored", "current", "renews"],
            root.EnumerateObject().Select(member => member.Name));
        Assert.Equal("oidc", root.GetProperty("sign_in").GetString());
        Assert.Equal(OidcFixtures.Account, root.GetProperty("account").GetString());
        Assert.Equal(OidcFixtures.Authority, root.GetProperty("issuer").GetString());
        Assert.Equal("owner", root.GetProperty("role").GetString());
        Assert.True(root.GetProperty("renews").GetBoolean());
        Assert.True(root.GetProperty("credential_stored").GetBoolean());
        Assert.Contains(BrowserStep, cli.StderrLines);
        Assert.Contains(WaitingStep, cli.StderrLines);
        Assert.DoesNotContain(SignedIn, cli.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_browser_that_cannot_be_opened_falls_back_to_the_paste_question_which_insists_on_this_sign_in(bool deviceEndpoint)
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(
            cli,
            OidcFixtures.Discovery(device: deviceEndpoint),
            _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(SsoAccess)));
        cli.Browser.OnOpen = address =>
        {
            cli.Browser.Available = false;
            cli.Prompt.Answers.Enqueue("https://example.com/somewhere?code=x&state=y");
            cli.Prompt.Answers.Enqueue(PastedAnswer(address, state: "another-sign-in"));
            cli.Prompt.Answers.Enqueue(PastedAnswer(address));
        };

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(Enumerable.Repeat(BrowserSignIn.PasteQuestion, 3), cli.Prompt.Questions);
        Assert.Contains(
            "· No browser could be opened here. Open the address above in any browser, then paste the address it ends on.",
            cli.StdoutLines);
        Assert.Equal(
            deviceEndpoint,
            cli.StdoutLines.Contains("· Without a browser nearby, `kyberware login --device` signs in with a code on another device."));
        Assert.Equal(2, cli.StderrLines.Length);
        Assert.Matches(
            @"^! That is not the address the browser ended on: it starts with http://127\.0\.0\.1:\d+/callback\.$",
            cli.StderrLines[0]);
        Assert.Equal("! That address belongs to another sign-in. Paste the address from the sign-in started here.", cli.StderrLines[1]);
        Assert.Contains(SignedIn, cli.StdoutLines);
        Assert.Equal(OidcFixtures.Code, OidcFixtures.Form(Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath)).Body)["code"]);
    }

    [Fact]
    public async Task No_browser_prints_the_address_and_asks_for_the_address_the_browser_ended_on()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--no-browser");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Empty(cli.Browser.Opened);
        Assert.Equal([BrowserSignIn.PasteQuestion], cli.Prompt.Questions);
        Assert.Equal([ScriptedPrompt.StandardOutput], cli.Prompt.QuestionStreams);
        Assert.Equal("· Open this address in a browser on any computer and sign in:", cli.StdoutLines[0]);
        Assert.StartsWith(
            "  Address  https://login.example.com/realms/kyberware/protocol/openid-connect/auth?response_type=code&",
            cli.StdoutLines[1],
            StringComparison.Ordinal);
        Assert.Matches(
            @"^· The browser then ends on an address that starts with http://127\.0\.0\.1:\d+/callback\. If that page does not load, copy"
                + @" the whole address from the address bar and paste it here\.$",
            cli.StdoutLines[2]);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task Without_an_answer_the_wait_ends_after_5_minutes()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);
        cli.Browser.OnOpen = null;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(TimeSpan.FromMinutes(5), cli.Delays);
        Assert.Equal(
            [
                "✗ No answer from the browser arrived within 5 minutes.",
                "  Run `kyberware login` again. If the identity provider showed an error about the redirect address, it must allow"
                    + " http://127.0.0.1/callback (any port) for client kyberware-cli.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath));
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task Ctrl_C_while_the_browser_signs_in_stores_nothing_and_frees_the_port()
    {
        using CancellationTokenSource cancellation = new();
        using CliHarness cli = new() { Interactive = true, Cancellation = cancellation };
        _ = SetUpSingleSignOn(cli);
        int port = 0;
        cli.Browser.OnOpen = address =>
        {
            port = new Uri(OidcFixtures.Query(address).First(parameter => parameter.Key == "redirect_uri").Value).Port;
            cancellation.Cancel();
        };

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Contains("✗ The command was cancelled.", cli.StderrLines);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
        using TcpListener again = new(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Theory]
    [InlineData("error=access_denied&error_description=no", ExitCodes.Unauthorized, "The sign-in was refused or cancelled at the identity provider.")]
    [InlineData("error=server_error&error_description=Broken%0Abackend", ExitCodes.InvalidData, "The identity provider ended the sign-in with the error server_error: Broken.")]
    [InlineData("code=c&iss=https%3A%2F%2Fevil.example.com", ExitCodes.InvalidData, "The sign-in answer names another identity provider (https://evil.example.com), so it was not used.")]
    [InlineData("", ExitCodes.InvalidData, "The sign-in answer carries no code.")]
    public async Task Answers_that_are_no_sign_in_end_it_without_storing_anything(string query, int exitCode, string message)
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli, callback: new LoopbackCallback { Answer = state => query + "&state=" + state });

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(exitCode, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath));
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task An_answer_without_iss_is_refused_where_the_identity_provider_promises_it()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli, OidcFixtures.Discovery(issParameter: true));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The sign-in answer names another identity provider (none), so it was not used.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task An_ID_token_with_another_nonce_is_refused()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(
            cli,
            token: _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(SsoAccess, idToken: OidcFixtures.IdToken("another-nonce"))));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The identity provider's ID token does not belong to this sign-in.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AuthCommands.TenantPath));
        Assert.Equal(0, cli.Store.Count);
    }

    [Theory]
    [InlineData("invalid_grant", "The identity provider refused the sign-in code (invalid_grant).")]
    [InlineData("invalid_scope", "The identity provider refused the scopes openid profile email offline_access (invalid_scope).")]
    public async Task A_refused_code_exchange_ends_with_exit_5(string error, string message)
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli, token: _ => OidcFixtures.ErrorAnswer(error));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task The_device_sign_in_works_with_standard_input_redirected_and_polls_as_the_identity_provider_asks()
    {
        using CliHarness cli = new() { Interactive = true, InputRedirected = true };
        OidcFixtures.AnswerProvider(cli);
        cli.Answer(HttpMethod.Post, OidcFixtures.DevicePath, HttpStatusCode.OK, DeviceAnswer());
        cli.AnswerSequence(
            HttpMethod.Post,
            OidcFixtures.TokenPath,
            () => OidcFixtures.ErrorAnswer("authorization_pending"),
            () => OidcFixtures.ErrorAnswer("slow_down"),
            () => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.TokenAnswer(SsoAccess)));
        cli.AnswerTenant();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--device");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], cli.Delays);
        Assert.Empty(cli.Browser.Opened);
        Assert.Equal(
            [
                "· On any device, open the address below and enter the code. The code expires in 10 minutes.",
                "  Address  https://login.example.com/device",
                "  Code     WDJB-MJHT",
                "  Or open  https://login.example.com/device?user_code=WDJB-MJHT",
                "· Waiting for the sign-in. Press Ctrl+C to stop.",
                SignedIn,
                "· The sign-in of access-1 is stored in In-memory store for profile default.",
            ],
            cli.StdoutLines);
        CapturedRequest device = Assert.Single(cli.RequestsTo(HttpMethod.Post, OidcFixtures.DevicePath));
        Assert.Equal(["client_id", "scope", "audience"], OidcFixtures.FormNames(device.Body));
        Assert.Equal(OidcFixtures.Audience, OidcFixtures.Form(device.Body)["audience"]);
        List<CapturedRequest> polls = cli.RequestsTo(HttpMethod.Post, OidcFixtures.TokenPath);
        Assert.Equal(3, polls.Count);
        Assert.All(polls, poll => Assert.Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = OidcConstants.DeviceCodeGrant,
                ["device_code"] = "dEvIcE-cOdE-0123456789",
                ["client_id"] = OidcFixtures.ClientId,
            },
            OidcFixtures.Form(poll.Body)));
        Assert.True(cli.Store.Contains("default.oidc"));
        OidcFixtures.AssertNoTokenLeaked(cli, SsoAccess, OidcFixtures.RefreshToken, "dEvIcE-cOdE-0123456789");
    }

    [Theory]
    [InlineData("access_denied", ExitCodes.Unauthorized, "The sign-in was refused or cancelled at the identity provider.")]
    [InlineData("expired_token", ExitCodes.ServerError, "The code expired before the sign-in was completed.")]
    [InlineData("invalid_grant", ExitCodes.InvalidData, "The identity provider refused the sign-in code (invalid_grant).")]
    public async Task A_device_sign_in_the_identity_provider_ends_stores_nothing(string error, int exitCode, string message)
    {
        using CliHarness cli = new() { Interactive = true };
        OidcFixtures.AnswerProvider(cli);
        cli.Answer(HttpMethod.Post, OidcFixtures.DevicePath, HttpStatusCode.OK, DeviceAnswer());
        cli.AnswerSequence(HttpMethod.Post, OidcFixtures.TokenPath, () => OidcFixtures.ErrorAnswer(error));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--device");

        Assert.Equal(exitCode, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task A_device_code_expires_when_the_waits_reach_its_lifetime()
    {
        using CliHarness cli = new() { Interactive = true };
        OidcFixtures.AnswerProvider(cli);
        cli.Answer(HttpMethod.Post, OidcFixtures.DevicePath, HttpStatusCode.OK, DeviceAnswer(expiresIn: 10));
        cli.AnswerSequence(HttpMethod.Post, OidcFixtures.TokenPath, () => OidcFixtures.ErrorAnswer("authorization_pending"));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--device");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["✗ The code expired before the sign-in was completed.", "  Run `kyberware login --device` again."], cli.StderrLines);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], cli.Delays);
        Assert.Contains("· On any device, open the address below and enter the code. The code expires in 1 minute.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_device_sign_in_needs_the_device_endpoint()
    {
        using CliHarness cli = new() { Interactive = true };
        OidcFixtures.AnswerProvider(cli, OidcFixtures.Discovery(device: false));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--device");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The identity provider does not offer sign-in with a code on another device.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, OidcFixtures.DevicePath));
        Assert.Empty(cli.Browser.Opened);
    }

    [Theory]
    [InlineData(false, OidcFixtures.Authority, OidcFixtures.ClientId, OidcFixtures.Audience, "The server at https://go.example.test does not offer single sign-on.")]
    [InlineData(true, OidcFixtures.Authority, null, OidcFixtures.Audience, "The server offers single sign-on but names no client id for the CLI.")]
    [InlineData(true, "not an address", OidcFixtures.ClientId, OidcFixtures.Audience, "The server's single sign-on settings name no valid identity provider address.")]
    [InlineData(true, OidcFixtures.Authority, OidcFixtures.ClientId, " ", "The server names no token audience, so it refuses every single sign-on token.")]
    public async Task Server_settings_that_cannot_work_end_with_exit_5_before_the_identity_provider_is_asked(
        bool enabled,
        string? authority,
        string? clientId,
        string? audience,
        string message)
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(enabled, authority, clientId, audience));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.Host == OidcFixtures.Host);
        Assert.Empty(cli.Browser.Opened);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task An_address_that_does_not_publish_sign_in_settings_is_not_a_Kyberware_server()
    {
        using CliHarness cli = new() { Interactive = true, ServerNamesItsApi = false };
        cli.AnswerWith(HttpMethod.Get, "/api/v1/auth/config", _ => new HttpResponseMessage(HttpStatusCode.NotFound));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ The server at https://go.example.test does not answer like a Kyberware server: GET /api/v1/auth/config returned HTTP 404.",
                "  " + KyberwareApiClient.ServerAddressHint,
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task An_http_identity_provider_is_warned_about()
    {
        const string Authority = "http://login.example.com/realms/kyberware";
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(
            cli,
            OidcFixtures.Discovery(issuer: Authority),
            browser => OidcFixtures.Json(
                HttpStatusCode.OK,
                OidcFixtures.TokenAnswer(SsoAccess, idToken: OidcFixtures.IdToken(browser.Nonce, issuer: Authority))));
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(authority: Authority));

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! The identity provider's address uses http, so sign-in tokens cross the network unencrypted. Use https outside a local"
                    + " test setup.",
            ],
            cli.StderrLines);
    }

    [Theory]
    [InlineData(
        "other-api",
        "✗ The identity provider issued a token for other-api, but the server expects https://go.example.test. The CLI client did not"
            + " use this token.",
        "  Ask the identity provider's administrator to issue tokens for https://go.example.test to client kyberware-cli, or the server"
            + " operator to set the audience the identity provider uses.")]
    [InlineData(
        null,
        "✗ The identity provider issued a token for no audience, but the server expects https://go.example.test. The CLI client did not"
            + " use this token.",
        "  Ask the identity provider's administrator to issue tokens for https://go.example.test to client kyberware-cli, or the server"
            + " operator to set the audience the identity provider uses.")]
    [InlineData(
        OidcFixtures.Audience,
        "✗ The server did not accept the token from the identity provider.",
        "  Ask the server operator to check its single sign-on settings (identity provider https://login.example.com/realms/kyberware,"
            + " audience https://go.example.test); the server's log says why it refused the token.")]
    public async Task A_token_the_server_refuses_is_explained_by_its_audience_and_nothing_is_stored(string? audience, string message, string hint)
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(
            cli,
            token: browser => OidcFixtures.Json(
                HttpStatusCode.OK,
                OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(audience: audience), idToken: OidcFixtures.IdToken(browser.Nonce))));
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([message, hint], cli.StderrLines);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_sign_in_without_workspace_or_role_is_refused_and_nothing_is_stored()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ The server accepted the sign-in, but it found no active workspace or no role for your account.",
                "  Your account needs a workspace and a role from the identity provider, by default the claims kyberware_tenant (the"
                    + " workspace slug) and kyberware_role (owner, admin, editor or viewer). Ask its administrator; a suspended workspace"
                    + " also refuses sign-ins.",
            ],
            cli.StderrLines);
        Assert.Equal(0, cli.Store.Count);
    }

    [Fact]
    public async Task A_failed_configuration_write_puts_the_previous_sign_in_back()
    {
        using CliHarness cli = new() { Interactive = true };
        string previous = OidcFixtures.AccessToken(subject: "previous");
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, previous, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        _ = SetUpSingleSignOn(cli);
        string configFile = Path.Combine(cli.ConfigDirectory, ConfigStore.FileName);
        cli.OnRequest(AuthCommands.TenantPath, () =>
        {
            // config.json becomes a directory, so writing it fails after the sign-in is stored.
            File.Delete(configFile);
            Directory.CreateDirectory(configFile);
        });

        int exit = await cli.RunAsync("login", "--sso");

        Assert.NotEqual(ExitCodes.Success, exit);
        Assert.Contains("Cannot write the configuration file", cli.Stderr, StringComparison.Ordinal);
        OidcSessionRead read = await new OidcSessionStore(cli.Store, ProfileNames.Default).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(OidcFixtures.SessionId, read.HeadSessionId);
        SecretAssert.Same(previous, read.Session!.AccessToken);
    }

    [Fact]
    public async Task A_sign_in_replaces_the_API_key_the_profile_used_and_says_it_still_works_at_the_server()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(cli.Store.Contains(ProfileNames.Default));
        Assert.True(cli.Store.Contains("default.oidc"));
        Assert.Contains(
            "· API key AbCd1234, which profile default used before, was removed from In-memory store. It still works at"
                + " https://go.example.test until `kyberware keys revoke AbCd1234` revokes it.",
            cli.StdoutLines);
        Assert.Null((await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
    }

    [Fact]
    public async Task A_sign_in_with_an_API_key_removes_the_single_sign_on_the_profile_used()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.False(cli.Store.Contains("default.oidc"));
        Assert.False(cli.Store.Contains("default.oidc-1"));
        ProfileSettings profile = (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default];
        Assert.Null(profile.SignIn);
        Assert.Null(profile.Oidc);
        Assert.Equal(CliHarness.KeyPrefix, profile.KeyPrefix);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, OidcFixtures.RevocationPath));
    }

    [Fact]
    public async Task A_sign_in_moved_to_another_store_removes_the_previous_sign_in_from_the_store_it_used()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--sso", "--credential-store", "file");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(0, cli.Store.Count);
        Assert.True(cli.FileStore.Contains("default.oidc"));
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, OidcFixtures.RevocationPath));
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task A_sign_in_moved_to_another_store_removes_the_previous_sign_in_only_after_a_renewal_in_progress()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        _ = SetUpSingleSignOn(cli);
        using RenewalInProgress renewal = new(cli);
        cli.OnDelay = (_, _) => renewal.Holds ? renewal.FinishAsync() : Task.CompletedTask;

        int exit = await cli.RunAsync("login", "--sso", "--credential-store", "file");
        if (renewal.Holds)
        {
            // The removal did not wait for the lock, so the renewal writes its rotated session back after it.
            await renewal.FinishAsync();
        }

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(renewal.Finished);
        Assert.Equal(0, cli.Store.Count);
        Assert.Contains(OidcConstants.RefreshLockPoll, cli.Delays);
        Assert.True(cli.FileStore.Contains("default.oidc"));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task A_renewal_that_keeps_the_lock_leaves_the_previous_sign_in_in_its_store_with_a_warning()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        _ = SetUpSingleSignOn(cli);
        using RenewalInProgress renewal = new(cli);

        int exit = await cli.RunAsync("login", "--sso", "--credential-store", "file");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(renewal.Holds);
        Assert.Contains(SignedIn, cli.StdoutLines);
        Assert.Equal(
            [
                "! The previous sign-in of profile default could not be removed from In-memory store. Another kyberware command is"
                    + " renewing the sign-in of profile default and did not finish within 2 minutes.",
            ],
            cli.StderrLines);
        Assert.Equal(OidcConstants.RefreshLockPolls, cli.Delays.Count(wait => wait == OidcConstants.RefreshLockPoll));
        Assert.True(cli.Store.Contains("default.oidc"));
        Assert.True(cli.FileStore.Contains("default.oidc"));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
    }

    [Fact]
    public async Task Ctrl_C_while_a_renewal_holds_the_lock_leaves_the_previous_sign_in_in_its_store_with_a_warning()
    {
        using CancellationTokenSource ctrlC = new();
        using CliHarness cli = new() { Interactive = true, Cancellation = ctrlC };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        _ = SetUpSingleSignOn(cli);
        using RenewalInProgress renewal = new(cli);
        cli.OnDelay = (_, _) => renewal.Holds ? ctrlC.CancelAsync() : Task.CompletedTask;

        int exit = await cli.RunAsync("login", "--sso", "--credential-store", "file");

        Assert.True(ctrlC.IsCancellationRequested);
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(SignedIn, cli.StdoutLines);
        Assert.Equal(
            ["! The previous sign-in of profile default could not be removed from In-memory store. The command was cancelled."],
            cli.StderrLines);
        Assert.True(cli.Store.Contains("default.oidc"));
        Assert.True(cli.FileStore.Contains("default.oidc"));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_keyring_a_previous_sign_in_in_the_keyring_is_named_as_left_there(bool fileStoreAsked)
    {
        using CliHarness cli = new() { Interactive = true };
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        InMemoryCredentialStore keyring = cli.Store;
        string directory = UseFileFallback(cli);
        _ = SetUpSingleSignOn(cli);

        int exit = fileStoreAsked
            ? await cli.RunAsync("login", "--sso", "--credential-store", "file")
            : await cli.RunAsync("login", "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                .. fileStoreAsked ? Array.Empty<string>() : [NoKeyringWarning],
                PreviousSignInInKeyring,
                PreviousSignInByHand,
            ],
            cli.StderrLines);
        Assert.True(keyring.Contains("default.oidc"));
        Assert.True(File.Exists(Path.Combine(directory, "default.oidc")));
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
    }

    [Fact]
    public async Task Without_a_keyring_a_sign_in_with_an_API_key_names_the_single_sign_on_left_in_the_keyring()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, SsoAccess, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        InMemoryCredentialStore keyring = cli.Store;
        _ = UseFileFallback(cli);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--with-token");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(PreviousSignInInKeyring, cli.StderrLines);
        Assert.Contains(PreviousSignInByHand, cli.StderrLines);
        Assert.True(keyring.Contains("default.oidc"));
        Assert.Null((await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].SignIn);
    }

    [Fact]
    public async Task An_http_server_address_is_warned_about_for_the_sign_in_token()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("login", "--server", "http://go.example.test", "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "! The server address uses http, so the sign-in token crosses the network unencrypted. Use https outside a local test setup.",
            cli.StderrLines);
    }

    [Fact]
    public async Task Credential_store_file_keeps_the_sign_in_in_the_file_store()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso", "--profile", "acme", "--credential-store", "file");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(cli.FileStore.Contains("acme.oidc"));
        Assert.Equal(0, cli.Store.Count);
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles["acme"].CredentialStore);
    }

    [Fact]
    public async Task Without_a_keyring_the_sign_in_goes_to_the_file_store_with_a_warning()
    {
        using CliHarness cli = new() { Interactive = true };
        string directory = UseFileFallback(cli);
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! No operating system keyring is available, so the sign-in is kept in a file that only you can read."],
            cli.StderrLines);
        Assert.Contains(
            "· The sign-in of alice@example.com is stored in the credentials folder " + directory + " for profile default.",
            cli.StdoutLines);
        Assert.Equal(CredentialStoreFactory.FileKind, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].CredentialStore);
        Assert.True(File.Exists(Path.Combine(directory, "default.oidc")));
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_is_named_as_winning_over_the_sign_in_just_stored()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        _ = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! KYBERWARE_API_KEY is set, so commands use that key instead of the sign-in just stored."],
            cli.StderrLines);
        Assert.True(cli.Store.Contains("default.oidc"));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Signing_in_with_single_sign_on_for_another_profile_keeps_the_current_profile()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedProfileAsync(ProfileNames.Default);
        _ = SetUpSingleSignOn(cli);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("login", "--server", "https://staging.example.test", "--sso", "--profile", "staging");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ProfileNames.Default, (await cli.LoadConfigAsync()).CurrentProfile);
        Assert.Contains(
            "· Profile default stays the current profile. Use --profile staging or `kyberware profile use staging` to work with this one.",
            cli.StdoutLines);
    }

    [Fact]
    public async Task The_port_is_remembered_for_the_next_sign_in()
    {
        int port = FreePort();
        using CliHarness cli = new() { Interactive = true };
        LoopbackCallback browser = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(port, browser.RedirectUri.Port);
        Assert.Equal(port, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].Oidc!.RedirectPort);
    }

    [Fact]
    public async Task The_remembered_port_is_used_again_without_port()
    {
        // A port no connection used yet: Windows keeps a port that answered a browser in TIME_WAIT for a while.
        int port = FreePort();
        using CliHarness cli = new() { Interactive = true };
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            ProfileNames.Default,
            SsoAccess,
            OidcFixtures.RefreshToken,
            cli.Now.AddHours(1),
            OidcFixtures.Settings() with { RedirectPort = port });
        LoopbackCallback browser = SetUpSingleSignOn(cli);

        int exit = await cli.RunAsync("login", "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(port, browser.RedirectUri.Port);
        Assert.Equal(port, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].Oidc!.RedirectPort);
    }

    [Fact]
    public async Task An_interactive_sign_in_on_a_server_with_single_sign_on_asks_and_signs_in_in_the_browser_on_yes()
    {
        using CliHarness cli = new() { Interactive = true };
        _ = SetUpSingleSignOn(cli);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([AuthCommands.SsoQuestion], cli.Prompt.Questions);
        Assert.Single(cli.Browser.Opened);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, OidcConstants.AuthConfigPath));
        Assert.Equal(ProfileSettings.OidcSignIn, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].SignIn);
    }

    [Fact]
    public async Task No_to_the_single_sign_on_question_asks_for_the_API_key()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson());
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([AuthCommands.SsoQuestion, "API key:"], cli.Prompt.Questions);
        Assert.Empty(cli.Browser.Opened);
        Assert.Equal(CliHarness.KeyPrefix, (await cli.LoadConfigAsync()).Profiles[ProfileNames.Default].KeyPrefix);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.Host == OidcFixtures.Host);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("offline")]
    [InlineData("off")]
    public async Task A_probe_that_finds_no_single_sign_on_asks_for_the_key_without_a_word(string answer)
    {
        using CliHarness cli = new() { Interactive = true };
        if (answer == "offline")
        {
            cli.AnswerWith(HttpMethod.Get, OidcConstants.AuthConfigPath, _ => throw new HttpRequestException("No connection could be made."));
        }
        else if (answer == "off")
        {
            cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(enabled: false));
        }

        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["API key:"], cli.Prompt.Questions);
        Assert.Equal(OidcConstants.AuthConfigPath, cli.Requests[0].Uri.AbsolutePath);
        Assert.False(cli.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.Equal([SignedIn, "· Key AbCd1234 is stored in In-memory store for profile default."], cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Single_sign_on_without_an_audience_is_not_offered_and_only_verbose_output_says_why(bool verbose)
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(audience: ""));
        cli.AnswerTenant();
        cli.AnswerKeys("owner");
        cli.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = verbose
            ? await cli.RunAsync("login", "--server", CliHarness.Server, "--verbose")
            : await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["API key:"], cli.Prompt.Questions);
        Assert.Equal(verbose, cli.Stderr.Contains(OidcLogin.NoAudienceLine, StringComparison.Ordinal));
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_signs_in_without_a_probe()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson());
        cli.AnswerTenant();
        cli.AnswerKeys("owner");

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, OidcConstants.AuthConfigPath));
    }

    [Fact]
    public async Task Without_a_terminal_for_the_steps_an_interactive_sign_in_asks_for_the_key_without_a_probe()
    {
        using TerminalRun run = new(inputRedirected: false, outputRedirected: false, errorRedirected: true);
        run.Answer(OidcConstants.AuthConfigPath, _ => OidcFixtures.Json(HttpStatusCode.OK, OidcFixtures.AuthConfigJson()));
        run.Answer(AuthCommands.TenantPath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, CliHarness.TenantJson));
        run.Prompt.Answers.Enqueue(CliHarness.ApiKey);

        int exit = await run.RunAsync("login", "--server", CliHarness.Server, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["API key:"], run.Prompt.Questions);
        Assert.DoesNotContain(run.Requests, request => request.Uri.AbsolutePath == OidcConstants.AuthConfigPath);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("key", false)]
    [InlineData("signed-out key profile", true)]
    [InlineData("oidc", true)]
    public void The_single_sign_on_question_defaults_to_no_for_a_profile_with_an_API_key(string? existing, bool expected)
    {
        ProfileSettings? settings = existing switch
        {
            null => null,
            "key" => new ProfileSettings { Server = CliHarness.Server, KeyPrefix = CliHarness.KeyPrefix },
            "oidc" => new ProfileSettings { Server = CliHarness.Server, SignIn = ProfileSettings.OidcSignIn, KeyPrefix = "x" },
            _ => new ProfileSettings { Server = CliHarness.Server, SignIn = ProfileSettings.ApiKeySignIn },
        };

        Assert.Equal(expected, AuthCommands.DefaultSsoAnswer(settings));
    }

    /// <summary>
    /// Answers the server's settings, the discovery document, the token endpoint and the workspace, and lets the fake
    /// browser bring the sign-in back to the loopback listener.
    /// </summary>
    internal static LoopbackCallback SetUpSingleSignOn(
        CliHarness cli,
        JsonObject? discovery = null,
        Func<LoopbackCallback, HttpResponseMessage>? token = null,
        LoopbackCallback? callback = null)
    {
        LoopbackCallback browser = callback ?? new LoopbackCallback();
        OidcFixtures.AnswerProvider(cli, discovery);
        cli.AnswerWith(
            HttpMethod.Post,
            OidcFixtures.TokenPath,
            _ => token?.Invoke(browser)
                ?? OidcFixtures.Json(
                    HttpStatusCode.OK,
                    OidcFixtures.TokenAnswer(SsoAccess, OidcFixtures.RefreshToken, OidcFixtures.IdToken(browser.Nonce))));
        cli.AnswerTenant();
        cli.Browser.Available = true;
        cli.Browser.OnOpen = browser.Open;
        return browser;
    }

    /// <summary>A port of 127.0.0.1 that is free now and that no connection has used.</summary>
    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>The address the browser ends on after a sign-in, as the user pastes it.</summary>
    private static string PastedAnswer(Uri authorization, string? state = null)
    {
        Dictionary<string, string> parameters = OidcFixtures.Query(authorization)
            .ToDictionary(parameter => parameter.Key, parameter => parameter.Value, StringComparer.Ordinal);
        return parameters["redirect_uri"] + "?code=" + OidcFixtures.Code + "&state=" + Uri.EscapeDataString(state ?? parameters["state"]);
    }

    /// <summary>The answer of the device authorization endpoint.</summary>
    private static string DeviceAnswer(int expiresIn = 600) =>
        new JsonObject
        {
            ["device_code"] = "dEvIcE-cOdE-0123456789",
            ["user_code"] = "WDJB-MJHT",
            ["verification_uri"] = "https://login.example.com/device",
            ["verification_uri_complete"] = "https://login.example.com/device?user_code=WDJB-MJHT",
            ["expires_in"] = expiresIn,
            ["interval"] = 5,
        }.ToJsonString();

    /// <summary>Writes a profile with a given store and key prefix into <c>config.json</c>, as the current one.</summary>
    private static async Task WriteProfileAsync(CliHarness cli, string name, string server, string credentialStore, string? keyPrefix)
    {
        ConfigStore store = new(cli.CreateEnvironment());
        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);
        config.Profiles[name] = new ProfileSettings { Server = server, CredentialStore = credentialStore, KeyPrefix = keyPrefix };
        config.CurrentProfile = name;
        await store.SaveAsync(config, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Maps the stores as a computer without a keyring does: <c>keyring</c> falls back to the file that
    /// <c>file</c> names too.
    /// </summary>
    /// <returns>The directory of the credential files.</returns>
    private static string UseFileFallback(CliHarness cli)
    {
        string directory = Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] = new FileCredentialStore(directory, isFallback: true);
        cli.StoresByKind[CredentialStoreFactory.FileKind] = new FileCredentialStore(directory);
        return directory;
    }

    /// <summary>
    /// A renewal of the sign-in of profile default in another command: it read the previous session from the keyring
    /// and took the refresh lock as soon as the sign-in released it. The run shows that moment when it next asks for the
    /// keyring store after the new session is in the file store, which only the removal of the previous sign-in does.
    /// The lock is held as <see cref="RefreshLock"/> holds it, with the lock file open without sharing, until
    /// <see cref="FinishAsync"/> writes the rotated session back and releases it.
    /// </summary>
    private sealed class RenewalInProgress : IDisposable
    {
        /// <summary>The harness of the run.</summary>
        private readonly CliHarness _cli;

        /// <summary>The open lock file while the renewal holds the lock.</summary>
        private FileStream? _lock;

        /// <summary>Waits for the moment the renewal takes the lock.</summary>
        /// <param name="cli">The harness of the run.</param>
        public RenewalInProgress(CliHarness cli)
        {
            _cli = cli;
            cli.OnStoreRequest = kind =>
            {
                if (_lock is null
                    && string.Equals(kind, CredentialStoreFactory.KeyringKind, StringComparison.Ordinal)
                    && cli.FileStore.Contains("default.oidc"))
                {
                    _lock = new FileStream(
                        Path.Combine(cli.ConfigDirectory, RefreshLock.DirectoryName, "default.oidc.lock"),
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None);
                }
            };
        }

        /// <summary>Whether the renewal holds the lock now.</summary>
        public bool Holds => _lock is not null && !Finished;

        /// <summary>Whether the renewal wrote its session back and released the lock.</summary>
        public bool Finished { get; private set; }

        /// <summary>Writes the rotated session back under the session id it read, then releases the lock.</summary>
        /// <returns>A task that completes when the lock is released.</returns>
        public async Task FinishAsync()
        {
            await new OidcSessionStore(_cli.Store, ProfileNames.Default).WriteAsync(
                new OidcSession(OidcFixtures.SessionId, OidcFixtures.AccessToken(subject: "renewed"), "rotated-refresh-token", _cli.Now.AddHours(1)),
                TestContext.Current.CancellationToken);
            Finished = true;
            _lock?.Dispose();
        }

        /// <summary>Releases the lock if the renewal still holds it.</summary>
        public void Dispose() => _lock?.Dispose();
    }
}
