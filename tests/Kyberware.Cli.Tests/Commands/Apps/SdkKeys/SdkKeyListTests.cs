using System.Net;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands.Apps.SdkKeys;

public sealed class SdkKeyListTests
{
    private static readonly string KeysPath = WorkspaceFixtures.SdkKeysPath();

    [Fact]
    public async Task The_table_shows_prefix_status_creation_and_id_newest_first()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerKeys(cli, WorkspaceFixtures.SdkKeyObject(), WorkspaceFixtures.RevokedSdkKeyObject());

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(3, lines.Length);
        Assert.Equal(["Prefix", "Status", "Created", "ID"], AppTestData.Cells(lines[0]));
        Assert.Equal(["SdKy1234", "active", "2026-11-25 10:00", WorkspaceFixtures.SdkKeyId], AppTestData.Cells(lines[1]));
        Assert.Equal(["SdKy5678", "revoked", "2026-11-10 10:00", WorkspaceFixtures.OtherSdkKeyId], AppTestData.Cells(lines[2]));
        Assert.Empty(cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Without_keys_the_table_says_how_to_create_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.AnswerApp(cli, WorkspaceFixtures.IosAppObject());
        AnswerKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", WorkspaceFixtures.IosAppId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["· App ios:com.example.shop has no SDK keys yet. Create one with `kyberware apps sdk-keys create ios:com.example.shop`."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Json_prints_the_keys_as_the_server_sent_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerKeys(cli, WorkspaceFixtures.SdkKeyObject(), WorkspaceFixtures.RevokedSdkKeyObject());

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", "com.example.shop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray items = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal(WorkspaceFixtures.SdkPrefix, items[0]!["prefix"]!.GetValue<string>());
        Assert.False(items[1]!["is_active"]!.GetValue<bool>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_the_raw_values()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerKeys(cli, WorkspaceFixtures.SdkKeyObject(), WorkspaceFixtures.RevokedSdkKeyObject());

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", "com.example.shop", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,app_id,prefix,active,created_at",
            WorkspaceFixtures.SdkKeyId + "," + WorkspaceFixtures.IosAppId + ",SdKy1234,true,2026-11-25T10:00:00.0000000+00:00",
            WorkspaceFixtures.OtherSdkKeyId + "," + WorkspaceFixtures.IosAppId + ",SdKy5678,false,2026-11-10T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_when_the_keys_are_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Get, KeysPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", "com.example.shop", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadAppsError, "GET " + KeysPath);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_when_the_app_is_looked_up()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "list", "com.example.shop");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadAppsError);
        Assert.Single(cli.Requests);
    }

    private static void AnswerKeys(CliHarness cli, params JsonObject[] keys) =>
        cli.Answer(HttpMethod.Get, KeysPath, HttpStatusCode.OK, WorkspaceFixtures.SdkKeys(keys));
}
