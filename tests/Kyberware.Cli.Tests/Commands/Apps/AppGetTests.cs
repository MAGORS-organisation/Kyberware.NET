using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppGetTests
{
    [Fact]
    public async Task An_ios_app_shows_its_apple_details_and_where_its_sdk_keys_are()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(appClip: "com.example.shop.clip"));
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("apps", "get", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("iOS · com.example.shop", cli.DetailValue("App"));
        Assert.Equal(WorkspaceFixtures.IosAppId, cli.DetailValue("ID"));
        Assert.Equal("ABCDE12345", cli.DetailValue("Team id"));
        Assert.Equal("ABCDE12345.com.example.shop", cli.DetailValue("Apple app id"));
        Assert.Equal("123456789", cli.DetailValue("App Store id"));
        Assert.Equal("com.example.shop.clip", cli.DetailValue("App Clip"));
        Assert.Equal(WorkspaceFixtures.AppStoreUrl + " (derived)", cli.DetailValue("Store URL"));
        Assert.Equal("-", cli.DetailValue("Custom scheme"));
        Assert.Equal("go.example.com", cli.DetailValue("Domains"));
        Assert.Equal("2026-11-02 10:00", cli.DetailValue("Created"));
        Assert.Null(cli.DetailValue("Fingerprints"));
        Assert.Equal("· SDK keys: `kyberware apps sdk-keys list com.example.shop`", cli.StdoutLines[^1]);
        Assert.Equal(11, cli.StdoutLines.Length);
        Assert.Empty(cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task An_android_app_shows_every_fingerprint_on_a_row_of_its_own_and_the_warnings_of_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject(
                fingerprints: [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint],
                warnings: [WorkspaceFixtures.NoFingerprintWarning]),
            WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("apps", "get", "android:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Android · com.example.shop", cli.DetailValue("App"));
        Assert.Equal(WorkspaceFixtures.Fingerprint, cli.DetailValue("Fingerprints"));
        int first = Array.FindIndex(cli.StdoutLines, line => line.StartsWith("Fingerprints", StringComparison.Ordinal));
        string next = cli.StdoutLines[first + 1];
        Assert.StartsWith(" ", next, StringComparison.Ordinal);
        Assert.Equal(WorkspaceFixtures.OtherFingerprint, next.Trim());
        Assert.Equal(WorkspaceFixtures.PlayStoreUrl + " (derived)", cli.DetailValue("Store URL"));
        Assert.Null(cli.DetailValue("Team id"));
        Assert.Null(cli.DetailValue("Apple app id"));
        Assert.Equal("· SDK keys: `kyberware apps sdk-keys list android:com.example.shop`", cli.StdoutLines[^1]);
        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], cli.StderrLines);
    }

    [Fact]
    public async Task An_android_app_shows_its_play_signing_fingerprints_after_its_own()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject app = WorkspaceFixtures.AndroidAppObject(fingerprints: [WorkspaceFixtures.Fingerprint]);
        app["play_signing_fingerprints"] = new JsonArray(WorkspaceFixtures.OtherFingerprint);
        WorkspaceFixtures.AnswerApps(cli, app);
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("apps", "get", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(WorkspaceFixtures.Fingerprint, cli.DetailValue("Fingerprints"));
        Assert.Equal(WorkspaceFixtures.OtherFingerprint, cli.DetailValue("Play fingerprints"));
    }

    [Fact]
    public async Task An_app_named_by_its_id_is_read_on_its_own_and_named_with_its_platform()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.AnswerApp(cli, WorkspaceFixtures.IosAppObject(domainIds: []));

        int exit = await cli.RunAsync("apps", "get", WorkspaceFixtures.IosAppId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("-", cli.DetailValue("Domains"));
        Assert.Equal("· SDK keys: `kyberware apps sdk-keys list ios:com.example.shop`", cli.StdoutLines[^1]);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(WorkspaceFixtures.AppPath(), request.Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_bundle_id_with_shell_syntax_is_revealed_and_the_hint_names_the_app_by_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.AnswerApp(cli, WorkspaceFixtures.InjectionAppObject(domainIds: []), WorkspaceFixtures.InjectionAppId);

        int exit = await cli.RunAsync("apps", "get", WorkspaceFixtures.InjectionAppId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("iOS · " + WorkspaceFixtures.InjectionBundleRevealed, cli.DetailValue("App"));
        Assert.Equal("ABCDE12345." + WorkspaceFixtures.InjectionBundleRevealed, cli.DetailValue("Apple app id"));
        Assert.Equal("· SDK keys: `kyberware apps sdk-keys list " + WorkspaceFixtures.InjectionAppId + "`", cli.StdoutLines[^1]);
        Assert.DoesNotContain("\u202E", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_prints_the_app_as_the_server_sent_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.AndroidAppObject(warnings: [WorkspaceFixtures.NoFingerprintWarning]));

        int exit = await cli.RunAsync("apps", "get", "com.example.shop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode app = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.AndroidAppId, app["id"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.NoFingerprintWarning, app["warnings"]![0]!.GetValue<string>());
        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("apps", "get", "com.example.shop", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,platform,bundle_id,team_id,store_id,store_url,custom_scheme,app_clip_bundle_id,domains,fingerprints,warnings,created_at",
            WorkspaceFixtures.IosAppId + ",ios,com.example.shop,ABCDE12345,123456789,,,,go.example.com,,0,2026-11-02T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task An_unknown_bundle_id_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("apps", "get", "com.example.other");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ There is no app with the bundle id com.example.other in this workspace.",
                "  `kyberware apps list` shows the registered apps.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_bundle_id_of_both_platforms_must_be_narrowed_down()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, AppTestData.BothPlatforms());

        int exit = await cli.RunAsync("apps", "get", "com.example.shop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ The bundle id com.example.shop is registered for iOS and Android.",
                "  Name one: ios:com.example.shop or android:com.example.shop.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_when_the_list_is_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "get", "com.example.shop", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadAppsError, "GET " + WorkspaceFixtures.AppsPath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_when_the_app_is_read_by_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppPath());

        int exit = await cli.RunAsync("apps", "get", WorkspaceFixtures.IosAppId, "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadAppsError, "GET " + WorkspaceFixtures.AppPath());
    }
}
