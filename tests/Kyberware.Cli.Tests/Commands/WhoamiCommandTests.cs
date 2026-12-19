using System.Net;
using System.Text.Json;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Credentials.Oidc;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands;

public sealed class WhoamiCommandTests
{
    [Fact]
    public async Task Shows_the_workspace_and_the_role_and_scopes_the_server_lists()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("admin", "links:read", "keys:read");

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(CliHarness.Server, cli.DetailValue("Server"));
        Assert.Equal(ProfileNames.Default, cli.DetailValue("Profile"));
        Assert.Equal("Acme Corp (acme)", cli.DetailValue("Workspace"));
        Assert.Equal(CliHarness.KeyPrefix, cli.DetailValue("Key prefix"));
        Assert.Equal("ci-deploy", cli.DetailValue("Key name"));
        Assert.Equal("admin", cli.DetailValue("Role"));
        Assert.Equal("links:read, keys:read", cli.DetailValue("Scopes"));
        Assert.Equal("In-memory store", cli.DetailValue("Credential"));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Says_role_and_scopes_are_not_visible_when_the_key_list_is_forbidden()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Acme Corp (acme)", cli.DetailValue("Workspace"));
        Assert.Equal(AuthCommands.NotVisible, cli.DetailValue("Role"));
        Assert.Equal(AuthCommands.NotVisible, cli.DetailValue("Scopes"));
        Assert.Equal(OutputWriter.AbsentValue, cli.DetailValue("Key name"));
        Assert.Contains(
            "· Role and scopes are not visible to this key. Only admin and owner keys may list the workspace's keys.",
            cli.StdoutLines);
    }

    [Fact]
    public async Task Shows_the_role_and_scopes_recorded_in_the_profile_marked_as_recorded()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, role: "editor", scopes: ["links:read", "links:write"]);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("editor (recorded at sign-in)", cli.DetailValue("Role"));
        Assert.Equal("links:read, links:write (recorded at sign-in)", cli.DetailValue("Scopes"));
    }

    [Fact]
    public async Task Json_output_is_one_object_in_the_wire_format()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");

        int exit = await cli.RunAsync("whoami", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(CliHarness.Server, root.GetProperty("server").GetString());
        Assert.Equal(ProfileNames.Default, root.GetProperty("profile").GetString());
        Assert.Equal("acme", root.GetProperty("workspace").GetProperty("slug").GetString());
        Assert.Equal(CliHarness.KeyPrefix, root.GetProperty("key_prefix").GetString());
        Assert.Equal("ci-deploy", root.GetProperty("key_name").GetString());
        Assert.Equal("owner", root.GetProperty("role").GetString());
        Assert.Equal(0, root.GetProperty("scopes").GetArrayLength());
        Assert.Equal("server", root.GetProperty("identity_source").GetString());
        Assert.Equal("In-memory store", root.GetProperty("credential_source").GetString());
        Assert.Equal("api_key", root.GetProperty("sign_in").GetString());
        Assert.False(root.TryGetProperty("renews", out _));
        Assert.False(root.TryGetProperty("issuer", out _));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Json_output_without_key_visibility_has_no_role()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("whoami", "--output", "json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal("not_visible", document.RootElement.GetProperty("identity_source").GetString());
        Assert.False(document.RootElement.TryGetProperty("role", out _));
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_and_KYBERWARE_SERVER_work_without_a_profile()
    {
        using CliHarness cli = new();
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        cli.Variables[CliEnvironment.ServerVariable] = CliHarness.Server;
        cli.AnswerTenant();
        cli.AnswerKeys("viewer");

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(CliEnvironment.ApiKeyVariable, cli.DetailValue("Credential"));
        Assert.Equal(0, cli.Store.Count);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Without_a_sign_in_whoami_ends_with_exit_code_4()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains("kyberware login", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_a_keyring_a_key_kept_in_the_keyring_is_not_reported_as_missing()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.StoresByKind[CredentialStoreFactory.KeyringKind] =
            new FileCredentialStore(Path.Combine(cli.ConfigDirectory, FileCredentialStore.DirectoryName), isFallback: true);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains(
            "✗ The key of profile default is in the operating system keyring, which is not available in this session.",
            cli.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("where the keyring is available", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("there is no stored API key", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_refused_key_ends_with_exit_code_4()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains(ProblemTranslator.UnauthorizedMessage, cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_stored_key_is_not_sent_to_a_different_server()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami", "--server", "https://elsewhere.example.test");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_stored_key_that_is_not_the_recorded_one_is_never_sent()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains("is not the key recorded for https://go.example.test, so it is not sent", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("kyberware login", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_key_missing_from_a_visible_key_list_is_reported_as_not_listed()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerTenant();
        cli.AnswerKeysWithoutThisKey();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(AuthCommands.NotListed, cli.DetailValue("Role"));
        Assert.Equal(AuthCommands.NotListed, cli.DetailValue("Scopes"));
        Assert.Contains("! This key is not in the workspace's key list: it may have been revoked.", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("only admin and owner keys", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_missing_from_a_visible_key_list_shows_what_was_recorded_at_sign_in()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, role: "editor", scopes: ["links:read"]);
        cli.AnswerTenant();
        cli.AnswerKeysWithoutThisKey();

        int exit = await cli.RunAsync("whoami", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal(WhoamiResult.NotListed, document.RootElement.GetProperty("identity_source").GetString());
        Assert.Equal("editor", document.RootElement.GetProperty("role").GetString());
        Assert.Contains("may have been revoked", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_output_has_the_same_columns_and_raw_values_whatever_the_key_may_see()
    {
        const string Header = "Server,Profile,Workspace,Key prefix,Key name,Role,Scopes,Credential,Sign-in,Account,Identity provider\r\n";

        using CliHarness visible = new();
        await visible.SeedProfileAsync(ProfileNames.Default);
        visible.AnswerTenant();
        visible.AnswerKeys("admin", "links:read", "keys:read");

        Assert.Equal(ExitCodes.Success, await visible.RunAsync("whoami", "--output", "csv"));
        Assert.Equal(
            Header + "https://go.example.test,default,acme,AbCd1234,ci-deploy,admin,links:read keys:read,In-memory store,api_key,,\r\n",
            visible.Stdout);

        using CliHarness hidden = new();
        await hidden.SeedProfileAsync(ProfileNames.Default);
        hidden.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Forbidden);
        hidden.AnswerStatus(AuthCommands.ApiKeysPath, HttpStatusCode.Forbidden);

        Assert.Equal(ExitCodes.Success, await hidden.RunAsync("whoami", "--output", "csv"));
        Assert.Equal(Header + "https://go.example.test,default,,AbCd1234,,,,In-memory store,api_key,,\r\n", hidden.Stdout);
    }

    [Fact]
    public async Task A_refused_key_of_a_named_profile_says_how_to_sign_in_to_that_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("whoami", "--profile", "staging");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains(ProblemTranslator.UnauthorizedMessage, cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("Sign in to this profile with `kyberware login --profile staging`.", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_page_at_the_address_is_a_server_error_that_names_the_address()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.AnswerText(AuthCommands.TenantPath, HttpStatusCode.OK, "<!doctype html><title>Welcome</title>", "text/html");

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "✗ The server at https://go.example.test does not answer like a Kyberware server: GET /api/v1/tenants/me returned text/html instead of JSON.",
            cli.Stderr,
            StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData("Bearer ")]
    [InlineData("é")]
    public async Task A_KYBERWARE_API_KEY_that_cannot_be_sent_is_named_with_the_way_out(string extra)
    {
        using CliHarness cli = new();
        cli.Variables[CliEnvironment.ApiKeyVariable] = extra + CliHarness.ApiKey;
        cli.Variables[CliEnvironment.ServerVariable] = CliHarness.Server;
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains("✗ KYBERWARE_API_KEY contains characters that cannot be sent to the server", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("unset it", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("stored credential", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("kyberware login", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_refused_KYBERWARE_API_KEY_says_to_replace_or_unset_it()
    {
        using CliHarness cli = new();
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        cli.Variables[CliEnvironment.ServerVariable] = CliHarness.Server;
        cli.Variables[CliEnvironment.ProfileVariable] = "staging";
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains("KYBERWARE_API_KEY holds a key the server refuses. Replace it, or unset it to use the stored key.", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--profile staging", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_sign_in_shows_its_account_identity_provider_role_and_session_without_reading_the_key_list()
    {
        using CliHarness cli = new();
        string access = OidcFixtures.AccessToken(role: "owner");
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, access, OidcFixtures.RefreshToken, cli.Now.AddHours(1));
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Server             https://go.example.test",
                "Profile            default",
                "Workspace          Acme Corp (acme)",
                "Signed in as       alice@example.com",
                "Identity provider  https://login.example.com/realms/kyberware",
                "Role               owner (from the sign-in token)",
                "Scopes             none: the role alone decides",
                "Session            renews itself until the identity provider ends it",
                "Credential         In-memory store",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(AuthCommands.TenantPath, request.Uri.AbsolutePath);
        cli.AssertBearerOnEveryRequest(access);
        OidcFixtures.AssertNoTokenLeaked(cli, access, OidcFixtures.RefreshToken);
    }

    [Fact]
    public async Task A_sign_in_without_role_account_or_refresh_token_says_what_is_not_known_and_when_it_ends()
    {
        using CliHarness cli = new();
        DateTimeOffset end = cli.Now.AddMinutes(45);
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            ProfileNames.Default,
            OidcFixtures.AccessToken(role: null),
            null,
            end,
            OidcFixtures.Settings(account: null));
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("not known", cli.DetailValue("Signed in as"));
        Assert.Equal("not known", cli.DetailValue("Role"));
        Assert.Equal("ends " + DisplayFormat.Timestamp(end, TimeZoneInfo.Utc), cli.DetailValue("Session"));
    }

    [Fact]
    public async Task A_sign_in_whose_workspace_is_refused_says_where_workspace_and_role_come_from()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null);
        cli.AnswerStatus(AuthCommands.TenantPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("not visible to this sign-in", cli.DetailValue("Workspace"));
        Assert.Equal("renews itself until the identity provider ends it", cli.DetailValue("Session"));
        Assert.Contains(
            "· The server found no active workspace or no role for this sign-in. Your workspace and role come from the identity provider;"
                + " ask its administrator.",
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_sign_in_in_json_has_no_key_and_names_the_sign_in()
    {
        using CliHarness cli = new();
        DateTimeOffset end = cli.Now.AddHours(1);
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, OidcFixtures.AccessToken(role: "admin"), OidcFixtures.RefreshToken, end);
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(
            [
                "server", "profile", "workspace", "role", "scopes", "identity_source", "credential_source", "sign_in", "account", "issuer",
                "token_expires_at", "renews",
            ],
            root.EnumerateObject().Select(member => member.Name));
        Assert.Equal("admin", root.GetProperty("role").GetString());
        Assert.Equal(0, root.GetProperty("scopes").GetArrayLength());
        Assert.Equal(WhoamiResult.FromToken, root.GetProperty("identity_source").GetString());
        Assert.Equal("oidc", root.GetProperty("sign_in").GetString());
        Assert.Equal(OidcFixtures.Account, root.GetProperty("account").GetString());
        Assert.Equal(OidcFixtures.Authority, root.GetProperty("issuer").GetString());
        Assert.Equal(end, root.GetProperty("token_expires_at").GetDateTimeOffset());
        Assert.True(root.GetProperty("renews").GetBoolean());
    }

    [Fact]
    public async Task A_sign_in_in_csv_has_the_fixed_columns_with_empty_key_fields()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, OidcFixtures.AccessToken(), OidcFixtures.RefreshToken, null);
        cli.AnswerTenant();

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami", "--output", "csv"));

        Assert.Equal(
            "Server,Profile,Workspace,Key prefix,Key name,Role,Scopes,Credential,Sign-in,Account,Identity provider\r\n"
                + "https://go.example.test,default,acme,,,owner,,In-memory store,oidc,alice@example.com,https://login.example.com/realms/kyberware\r\n",
            cli.Stdout);
    }

    [Fact]
    public async Task A_sign_in_that_expires_soon_is_renewed_before_the_request()
    {
        using CliHarness cli = new();
        string old = OidcFixtures.AccessToken(subject: "old");
        string renewed = OidcFixtures.AccessToken(subject: "renewed");
        _ = await OidcFixtures.SeedSessionAsync(cli, ProfileNames.Default, old, OidcFixtures.RefreshToken, cli.Now.AddSeconds(30));
        cli.Answer(HttpMethod.Post, OidcFixtures.TokenPath, HttpStatusCode.OK, OidcFixtures.TokenAnswer(renewed));
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([OidcFixtures.TokenPath, AuthCommands.TenantPath], cli.Requests.Select(request => request.Uri.AbsolutePath));
        bool bearer = string.Equals(
            "Bearer " + renewed,
            cli.RequestsTo(HttpMethod.Get, AuthCommands.TenantPath)[0].Headers["Authorization"],
            StringComparison.Ordinal);
        Assert.True(bearer, "The workspace was not read with the renewed token.");
        Assert.Empty(cli.Stderr);
        OidcFixtures.AssertNoTokenLeaked(cli, old, renewed, OidcFixtures.RefreshToken);
    }

    [Fact]
    public async Task A_token_source_that_describes_nothing_leaves_the_rows_to_the_settings()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal(WhoamiResult.NotKnown, document.RootElement.GetProperty("identity_source").GetString());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AuthCommands.ApiKeysPath));
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
    }
}
