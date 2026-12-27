using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Keys;

public sealed class KeyListTests
{
    private const string NoScopes = "none: the role alone decides";

    private const string Footer3 = "· 3 keys · new key: kyberware keys create --name <name> --role <role> · for scripts: --json";

    private const string BootstrapWarning =
        "! root-bootstrap is an Owner key without expiry. Replace it: `kyberware keys create --name <name> --role owner --expires-in 90d`,"
        + " sign in with the new key, then `kyberware keys revoke root-bootstrap`. Create the next owner key before that one expires.";

    [Fact]
    public async Task The_table_shows_every_column_marks_the_key_in_use_and_ends_with_the_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.EditorKeyObject(),
            WorkspaceFixtures.ExpiredKeyObject());

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["Name", "Prefix", "Role", "Scopes", "Expires", "Last used", "Status"], KeyTestSupport.Cells(lines[0]));
        Assert.Equal(
            ["laptop (in use)", CliHarness.KeyPrefix, "owner", NoScopes, "2027-03-01 12:00", "2026-12-01 11:00", "active"],
            KeyTestSupport.Cells(lines[1]));
        Assert.Equal(
            ["ci-links", WorkspaceFixtures.EditorPrefix, "editor", "links:read, links:write", "2027-02-28 10:00", "never", "active"],
            KeyTestSupport.Cells(lines[2]));
        Assert.Equal(
            ["dashboard", WorkspaceFixtures.ExpiredPrefix, "viewer", NoScopes, "2026-11-30 10:00", "never", "expired"],
            KeyTestSupport.Cells(lines[3]));
        Assert.Equal(Footer3, lines[4]);
        Assert.Equal(string.Empty, cli.Stderr);

        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(KeyTestSupport.KeysPath, request.Uri.AbsolutePath);
        Assert.Equal(KeyTestSupport.ListQuery, request.Uri.Query);
        KeyTestSupport.AssertNoIdempotencyKey(request);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_key_in_kyberware_api_key_is_the_one_marked_in_use()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.ApiKeyObject("ci-deploy", CliHarness.OtherKeyPrefix, "admin", WorkspaceFixtures.NumberedId(1)),
            WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("ci-deploy (in use)", KeyTestSupport.Cells(cli.StdoutLines[1])[0]);
        Assert.Equal("laptop", KeyTestSupport.Cells(cli.StdoutLines[2])[0]);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task All_asks_for_revoked_keys_too_and_shows_them_as_revoked()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.RevokedKeyObject());

        int exit = await cli.RunAsync("keys", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(KeyTestSupport.IncludeRevokedQuery, request.Uri.Query);
        Assert.Equal(
            ["old-laptop", WorkspaceFixtures.RevokedPrefix, "viewer", NoScopes, "never", "never", "revoked"],
            KeyTestSupport.Cells(cli.StdoutLines[2]));
        Assert.Equal(
            "· 2 keys · new key: kyberware keys create --name <name> --role <role> · for scripts: --json",
            cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task One_key_is_counted_in_the_singular()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 key · new key: kyberware keys create --name <name> --role <role> · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task Times_are_shown_in_the_local_time_zone()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] cells = KeyTestSupport.Cells(cli.StdoutLines[1]);
        Assert.Equal("2027-03-01 14:00", cells[4]);
        Assert.Equal("2026-12-01 13:00", cells[5]);
    }

    [Fact]
    public async Task An_empty_list_says_so_without_a_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli);

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· " + KeyListCommand.EmptyMessage], cli.StdoutLines);
    }

    [Fact]
    public async Task The_bootstrap_key_in_place_is_pointed_out_with_the_commands_that_replace_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.EditorKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject());

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(BootstrapWarning, KeyTestSupport.Flat(cli.StderrLines));
        Assert.Equal(
            ["root-bootstrap", WorkspaceFixtures.BootstrapPrefix, "owner", NoScopes, "never", "2026-11-30 08:00", "active"],
            KeyTestSupport.Cells(cli.StdoutLines[3]));
        Assert.Equal(Footer3, cli.StdoutLines[^1]);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task The_bootstrap_warning_goes_to_standard_error_in_every_machine_format(string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());

        int exit = await cli.RunAsync("keys", "list", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(BootstrapWarning, KeyTestSupport.Flat(cli.StderrLines));
        Assert.DoesNotContain("for scripts", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2027-06-01T00:00:00+00:00", null)]
    [InlineData(null, "2026-11-30T00:00:00+00:00")]
    public async Task A_bootstrap_key_with_an_expiry_or_revoked_is_no_risk(string? expiresAt, string? revokedAt)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(expiresAt, revokedAt));

        int exit = await cli.RunAsync("keys", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Json_is_the_array_of_keys_in_the_wire_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.RevokedKeyObject());

        int exit = await cli.RunAsync("keys", "list", "--all", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray items = Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout));
        Assert.Equal(2, items.Count);
        Assert.True(
            JsonNode.DeepEquals(WorkspaceFixtures.InUseKeyObject(), items[0]),
            "The JSON item differs from the key the server sent: " + items[0]!.ToJsonString());
        Assert.True(
            JsonNode.DeepEquals(WorkspaceFixtures.RevokedKeyObject(), items[1]),
            "The JSON item differs from the key the server sent: " + items[1]!.ToJsonString());
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Csv_has_one_row_per_key_with_scopes_joined_by_semicolons_and_iso_times()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.EditorKeyObject(), WorkspaceFixtures.RevokedKeyObject());

        int exit = await cli.RunAsync("keys", "list", "--all", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,name,prefix,role,scopes,status,expires_at,last_used_at,revoked_at,created_at",
            WorkspaceFixtures.EditorKeyId + ",ci-links," + WorkspaceFixtures.EditorPrefix
                + ",editor,links:read;links:write,active,2027-02-28T10:00:00.0000000+00:00,,,2026-11-25T10:00:00.0000000+00:00",
            WorkspaceFixtures.RevokedKeyId + ",old-laptop," + WorkspaceFixtures.RevokedPrefix
                + ",viewer,,revoked,,,2026-11-28T10:00:00.0000000+00:00,2026-11-05T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
    }

    [Fact]
    public async Task A_name_with_a_bidirectional_override_shows_it_as_a_replacement_character()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.ApiKeyObject("ci\u202Elinks", WorkspaceFixtures.EditorPrefix, "editor", WorkspaceFixtures.EditorKeyId));

        int exit = await cli.RunAsync("keys", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("ci\uFFFDlinks", KeyTestSupport.Cells(cli.StdoutLines[1])[0]);
    }

    [Fact]
    public async Task A_key_that_may_not_list_keys_gets_the_list_keys_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        KeyTestSupport.RefuseKeyList(cli);

        int exit = await cli.RunAsync("keys", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(
            lines,
            "✗ This API key may not list API keys: that needs an admin or owner key with the keys:read scope.");
        Assert.True(error >= 0, "The refusal is missing: " + cli.Stderr);
        Assert.Equal(KeyTestSupport.RefusedLine("GET", KeyTestSupport.KeysPath), lines[error + 1]);
        Assert.Equal(KeyTestSupport.WhoamiHint, lines[error + 2]);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task The_keys_group_lists_its_commands_in_help_order()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext("keys").Parse.RootCommandResult.Command;

        Command keys = root.Subcommands.Single(command => command.Name == "keys");

        Assert.Equal(["list", "create", "revoke"], keys.Subcommands.Select(command => command.Name).ToArray());
        Assert.Equal(KeyListCommand.Description, keys.Subcommands[0].Description);
        Assert.Equal("Create an API key. Its secret is shown once.", keys.Subcommands[1].Description);
        Assert.Equal("Revoke an API key. Asks you to type its name unless --yes is given.", keys.Subcommands[2].Description);
        Assert.Equal("List the API keys, newest first.", KeyListCommand.Description);
    }
}
