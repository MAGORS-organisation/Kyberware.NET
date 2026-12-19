using System.Text.Json;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Configuration;

public sealed class ConfigStoreTests
{
    [Fact]
    public void The_file_is_config_json_in_the_config_directory()
    {
        using ScratchDirectory scratch = new();
        CliEnvironment environment = scratch.CreateEnvironment();

        ConfigStore store = new(environment);

        Assert.Equal(Path.Combine(environment.ConfigDirectory, "config.json"), store.FilePath);
    }

    [Fact]
    public async Task A_missing_file_loads_as_an_empty_config()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(config.CurrentProfile);
        Assert.Empty(config.Profiles);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task An_empty_file_loads_as_an_empty_config()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(store.FilePath, "  \n", TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(config.Profiles);
    }

    [Fact]
    public async Task Save_then_load_round_trips_every_field()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        CliConfig config = new() { CurrentProfile = "staging" };
        config.Profiles["staging"] = new ProfileSettings
        {
            Server = "https://staging.example.com",
            CredentialStore = "file",
            KeyPrefix = "AbCd1234",
            Role = "admin",
            Scopes = ["links:read", "links:write"],
            WorkspaceSlug = "acme",
        };
        config.Profiles["default"] = new ProfileSettings { Server = "https://go.example.com" };

        await store.SaveAsync(config, TestContext.Current.CancellationToken);
        CliConfig loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("staging", loaded.CurrentProfile);
        Assert.Equal(["default", "staging"], loaded.Profiles.Keys);

        ProfileSettings staging = loaded.Profiles["staging"];
        Assert.Equal("https://staging.example.com", staging.Server);
        Assert.Equal("file", staging.CredentialStore);
        Assert.Equal("AbCd1234", staging.KeyPrefix);
        Assert.Equal("admin", staging.Role);
        Assert.Equal(["links:read", "links:write"], staging.Scopes);
        Assert.Equal("acme", staging.WorkspaceSlug);

        ProfileSettings defaults = loaded.Profiles["default"];
        Assert.Equal("https://go.example.com", defaults.Server);
        Assert.Equal("keyring", defaults.CredentialStore);
        Assert.Null(defaults.KeyPrefix);
        Assert.Null(defaults.Role);
        Assert.Null(defaults.Scopes);
        Assert.Null(defaults.WorkspaceSlug);
    }

    [Fact]
    public async Task The_file_uses_snake_case_names_and_omits_nulls()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        CliConfig config = new() { CurrentProfile = "default" };
        config.Profiles["default"] = new ProfileSettings
        {
            Server = "https://go.example.com",
            KeyPrefix = "AbCd1234",
            WorkspaceSlug = "acme",
        };

        await store.SaveAsync(config, TestContext.Current.CancellationToken);

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.FilePath, TestContext.Current.CancellationToken));
        JsonElement root = document.RootElement;
        Assert.Equal("default", root.GetProperty("current_profile").GetString());
        JsonElement profile = root.GetProperty("profiles").GetProperty("default");
        Assert.Equal("https://go.example.com", profile.GetProperty("server").GetString());
        Assert.Equal("keyring", profile.GetProperty("credential_store").GetString());
        Assert.Equal("AbCd1234", profile.GetProperty("key_prefix").GetString());
        Assert.Equal("acme", profile.GetProperty("workspace_slug").GetString());
        Assert.False(profile.TryGetProperty("role", out _));
        Assert.False(profile.TryGetProperty("scopes", out _));
        Assert.False(profile.TryGetProperty("sign_in", out _));
        Assert.False(profile.TryGetProperty("oidc", out _));
    }

    [Fact]
    public async Task A_single_sign_on_profile_round_trips_with_its_settings()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        DateTimeOffset signedInAt = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);
        CliConfig config = new() { CurrentProfile = "default" };
        config.Profiles["default"] = new ProfileSettings
        {
            Server = "https://kyberware.example.com",
            SignIn = ProfileSettings.OidcSignIn,
            Role = "owner",
            WorkspaceSlug = "acme",
            Oidc = new OidcSettings
            {
                Issuer = "https://id.example.com/realms/kyberware",
                ClientId = "kyberware-cli",
                Audience = "kyberware-api",
                Scopes = ["openid", "offline_access"],
                TokenEndpoint = "https://id.example.com/realms/kyberware/protocol/openid-connect/token",
                RevocationEndpoint = "https://id.example.com/realms/kyberware/protocol/openid-connect/revoke",
                RedirectPort = 8400,
                SessionId = "0123456789abcdef",
                Account = "jana@example.com",
                SignedInAt = signedInAt,
            },
        };

        await store.SaveAsync(config, TestContext.Current.CancellationToken);
        CliConfig loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        ProfileSettings profile = loaded.Profiles["default"];
        Assert.Equal("oidc", profile.SignIn);
        Assert.Null(profile.KeyPrefix);
        OidcSettings oidc = Assert.IsType<OidcSettings>(profile.Oidc);
        Assert.Equal("https://id.example.com/realms/kyberware", oidc.Issuer);
        Assert.Equal("kyberware-cli", oidc.ClientId);
        Assert.Equal("kyberware-api", oidc.Audience);
        Assert.Equal(["openid", "offline_access"], oidc.Scopes);
        Assert.Equal("https://id.example.com/realms/kyberware/protocol/openid-connect/token", oidc.TokenEndpoint);
        Assert.Equal("https://id.example.com/realms/kyberware/protocol/openid-connect/revoke", oidc.RevocationEndpoint);
        Assert.Equal(8400, oidc.RedirectPort);
        Assert.Equal("0123456789abcdef", oidc.SessionId);
        Assert.Equal("jana@example.com", oidc.Account);
        Assert.Equal(signedInAt, oidc.SignedInAt);

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.FilePath, TestContext.Current.CancellationToken));
        JsonElement written = document.RootElement.GetProperty("profiles").GetProperty("default");
        Assert.Equal("oidc", written.GetProperty("sign_in").GetString());
        JsonElement settings = written.GetProperty("oidc");
        string[] names = settings.EnumerateObject().Select(member => member.Name).ToArray();
        Assert.Equal(
            new[]
            {
                "issuer", "client_id", "audience", "scopes", "token_endpoint", "revocation_endpoint", "redirect_port", "session_id",
                "account", "signed_in_at",
            },
            names);
    }

    [Fact]
    public async Task A_profile_without_sign_in_is_an_api_key_profile_and_is_written_back_without_it()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(
            store.FilePath,
            """{"current_profile": "default", "profiles": {"default": {"server": "https://go.example.com", "key_prefix": "AbCd1234"}}}""",
            TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);
        await store.SaveAsync(config, TestContext.Current.CancellationToken);

        Assert.Null(config.Profiles["default"].SignIn);
        Assert.Null(config.Profiles["default"].Oidc);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.FilePath, TestContext.Current.CancellationToken));
        JsonElement written = document.RootElement.GetProperty("profiles").GetProperty("default");
        Assert.False(written.TryGetProperty("sign_in", out _));
        Assert.False(written.TryGetProperty("oidc", out _));
        Assert.Equal("AbCd1234", written.GetProperty("key_prefix").GetString());
    }

    [Fact]
    public async Task Hand_written_single_sign_on_settings_may_leave_out_anything()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(
            store.FilePath,
            """{"profiles": {"default": {"server": "https://go.example.com", "sign_in": "oidc", "oidc": {}}}}""",
            TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        ProfileSettings profile = config.Profiles["default"];
        Assert.Equal(ProfileSettings.OidcSignIn, profile.SignIn);
        OidcSettings oidc = Assert.IsType<OidcSettings>(profile.Oidc);
        Assert.Null(oidc.Issuer);
        Assert.Null(oidc.SessionId);
        Assert.Null(oidc.RedirectPort);
        Assert.Null(oidc.SignedInAt);
    }

    [Fact]
    public async Task Load_reads_a_hand_written_file()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(
            store.FilePath,
            """
            {
              // written by hand
              "current_profile": "default",
              "profiles": {
                "default": { "server": "https://go.example.com", "credential_store": "file", "scopes": ["links:read"], },
              },
              "unknown_setting": true
            }
            """,
            TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("default", config.CurrentProfile);
        Assert.Equal("file", config.Profiles["default"].CredentialStore);
        Assert.Equal(["links:read"], config.Profiles["default"].Scopes);
    }

    [Fact]
    public async Task A_blank_current_profile_counts_as_none()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(
            store.FilePath,
            "{\"current_profile\": \"\", \"profiles\": {\"default\": {\"server\": \"https://go.example.com\"}}}",
            TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(config.CurrentProfile);
    }

    [Fact]
    public async Task Load_accepts_a_byte_order_mark()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        byte[] json = System.Text.Encoding.UTF8.GetBytes("{\"current_profile\": \"default\"}");
        byte[] withByteOrderMark = [0xEF, 0xBB, 0xBF, .. json];
        await File.WriteAllBytesAsync(store.FilePath, withByteOrderMark, TestContext.Current.CancellationToken);

        CliConfig config = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("default", config.CurrentProfile);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"profiles\": {\"default\": {}}}")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": null}}}")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": \"  \"}}}")]
    [InlineData("{\"profiles\": {\"default\": null}}")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": 42}}}")]
    public async Task A_corrupt_file_is_a_usage_error(string content)
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(store.FilePath, content, TestContext.Current.CancellationToken);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.LoadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Contains(store.FilePath, error.Message, StringComparison.Ordinal);
        Assert.NotNull(error.Hint);
        Assert.DoesNotContain("Kyberware.Cli", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ProfileSettings", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("CliConfig", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"profiles\": {\"default\": {}}}", "The profile 'default' has no server.")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": null}}}", "The profile 'default' has no server.")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": 42}}}", "The server of profile 'default' is not a text value.")]
    [InlineData("{\"profiles\": [1]}", "\"profiles\" is not a JSON object.")]
    [InlineData("[]", "The file holds no JSON object.")]
    [InlineData("{\n  \"profiles\": {\n    \"default\": { \"server\": \"https://go.example.com\" \n", "The JSON is malformed at line 4, position 1.")]
    [InlineData("{\"profiles\": {\"default\": {\"server\": \"https://go.example.com\", \"scopes\": 7}}}", "A value at $.profiles.default.scopes does not have the expected type at line 1, position 74.")]
    [InlineData("{\"profiles\": {\"home\": {\"server\": \"https://go.example.com\"}, \"Work\": {\"server\": \"https://go.example.com\"}}}", "The profile name 'Work' is not valid. " + ProfileNames.Rule)]
    [InlineData("{\"current_profile\": \"Work\", \"profiles\": {\"home\": {\"server\": \"https://go.example.com\"}}}", "current_profile names 'Work', which is not a valid profile name. " + ProfileNames.Rule)]
    [InlineData("{\"profiles\": {\"kyberware_AbCd1234_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg\": {\"server\": \"https://go.example.com\"}}}", "The profile name '[redacted]' is not valid. " + ProfileNames.Rule)]
    public async Task A_corrupt_file_is_explained_in_the_terms_of_the_file(string content, string reason)
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Directory.CreateDirectory(scratch.ConfigDirectory);
        await File.WriteAllTextAsync(store.FilePath, content, TestContext.Current.CancellationToken);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.LoadAsync(TestContext.Current.CancellationToken));

        Assert.Equal($"The configuration file {store.FilePath} is not valid: {reason}", error.Message);
    }

    [Fact]
    public async Task Save_creates_the_directory_and_replaces_the_file()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());
        Assert.False(Directory.Exists(scratch.ConfigDirectory));

        CliConfig first = new() { CurrentProfile = "first" };
        await store.SaveAsync(first, TestContext.Current.CancellationToken);
        CliConfig second = new() { CurrentProfile = "second" };
        await store.SaveAsync(second, TestContext.Current.CancellationToken);

        CliConfig loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("second", loaded.CurrentProfile);
        string onlyFile = Assert.Single(Directory.GetFiles(scratch.ConfigDirectory));
        Assert.Equal(ConfigStore.FileName, Path.GetFileName(onlyFile));
    }

    [Fact]
    public async Task On_Unix_the_file_is_private_to_the_owner()
    {
        using ScratchDirectory scratch = new();
        ConfigStore store = new(scratch.CreateEnvironment());

        await store.SaveAsync(new CliConfig { CurrentProfile = "default" }, TestContext.Current.CancellationToken);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.FilePath));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(scratch.ConfigDirectory));
        }
    }
}
