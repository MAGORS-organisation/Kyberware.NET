using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppListTests
{
    [Fact]
    public async Task The_table_shows_platform_bundle_team_domains_store_and_creation()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject(),
            WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId]),
            WorkspaceFixtures.IosAppObject("com.example.news", WorkspaceFixtures.OtherAppId, storeId: null, domainIds: []));
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));

        int exit = await cli.RunAsync("apps", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["Platform", "Bundle id", "Team id", "Domains", "Store", "Created"], AppTestData.Cells(lines[0]));
        Assert.Equal(
            ["Android", "com.example.shop", "-", "go.example.com", "derived", "2026-11-02 10:00"],
            AppTestData.Cells(lines[1]));
        Assert.Equal(
            ["iOS", "com.example.shop", "ABCDE12345", "go.example.com, links.example.org", "derived", "2026-11-02 10:00"],
            AppTestData.Cells(lines[2]));
        Assert.Equal(["iOS", "com.example.news", "ABCDE12345", "-", "missing", "2026-11-02 10:00"], AppTestData.Cells(lines[3]));
        Assert.Equal("· 3 apps · details: kyberware apps get android:com.example.shop · for scripts: --json", lines[4]);
        Assert.DoesNotContain("https://", cli.Stdout, StringComparison.Ordinal);
        Assert.All(lines, line => Assert.InRange(line.TrimEnd().Length, 1, 120));
        Assert.Empty(cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_store_url_the_server_holds_is_shown_as_set()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(storeUrl: "https://apps.apple.com/sk/app/shop/id123", domainIds: []));

        int exit = await cli.RunAsync("apps", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("set", AppTestData.Cells(cli.StdoutLines[1])[4]);
        Assert.DoesNotContain("https://", cli.Stdout, StringComparison.Ordinal);
        Assert.Equal("· 1 app · details: kyberware apps get com.example.shop · for scripts: --json", cli.StdoutLines[2]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
    }

    [Fact]
    public async Task Without_access_to_the_domains_the_table_counts_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId]));
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("apps", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("2 (not visible)", AppTestData.Cells(cli.StdoutLines[1])[3]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Each_warning_of_the_server_names_its_app_in_every_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject(fingerprints: [], warnings: [WorkspaceFixtures.NoFingerprintWarning]),
            WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int table = await cli.RunAsync("apps", "list");
        string[] tableWarnings = cli.StderrLines;
        cli.ClearOutput();
        int json = await cli.RunAsync("apps", "list", "--json");

        Assert.Equal(ExitCodes.Success, table);
        Assert.Equal(ExitCodes.Success, json);
        string[] expected = ["! Android · com.example.shop: " + WorkspaceFixtures.NoFingerprintWarning];
        Assert.Equal(expected, tableWarnings);
        Assert.Equal(expected, cli.StderrLines);
    }

    [Fact]
    public async Task Without_apps_the_table_says_how_to_add_one_and_has_no_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("apps", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["· There are no apps yet. Add one with `kyberware apps add ios <bundle-id> --team-id <team-id>`."],
            cli.StdoutLines);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_bundle_id_with_shell_syntax_is_revealed_and_the_footer_names_the_app_by_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.InjectionAppObject(domainIds: []));

        int exit = await cli.RunAsync("apps", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(WorkspaceFixtures.InjectionBundleRevealed, AppTestData.Cells(cli.StdoutLines[1])[1]);
        Assert.Equal(
            "· 1 app · details: kyberware apps get " + WorkspaceFixtures.InjectionAppId + " · for scripts: --json",
            cli.StdoutLines[2]);
        Assert.DoesNotContain("\u202E", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_prints_the_apps_as_the_server_sent_them_without_reading_domains()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, AppTestData.BothPlatforms());

        int exit = await cli.RunAsync("apps", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray items = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal("android", items[0]!["platform"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.Fingerprint, items[0]!["cert_fingerprints"]![0]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.IosAppId, items[1]!["id"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.TeamId, items[1]!["team_id"]!.GetValue<string>());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_raw_values_hosts_fingerprints_and_the_number_of_warnings()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject(
                fingerprints: [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint],
                domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId],
                warnings: ["Check the Play signing fingerprints."]),
            WorkspaceFixtures.IosAppObject(appClip: "com.example.shop.clip", customScheme: "shop"));
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("apps", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,platform,bundle_id,team_id,store_id,store_url,custom_scheme,app_clip_bundle_id,domains,fingerprints,warnings,created_at",
            WorkspaceFixtures.AndroidAppId + ",android,com.example.shop,,,,,,go.example.com;" + WorkspaceFixtures.OtherDomainId + ","
                + WorkspaceFixtures.Fingerprint + ";" + WorkspaceFixtures.OtherFingerprint + ",1,2026-11-02T10:00:00.0000000+00:00",
            WorkspaceFixtures.IosAppId + ",ios,com.example.shop,ABCDE12345,123456789,,shop,com.example.shop.clip,go.example.com,,0,"
                + "2026-11-02T10:00:00.0000000+00:00",
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Equal(["! Android · com.example.shop: Check the Play signing fingerprints."], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_names_the_domains_by_id_when_the_key_may_not_read_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("apps", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("," + WorkspaceFixtures.DomainId + ",", cli.StdoutLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_with_the_scope_it_needs()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadAppsError, "GET " + WorkspaceFixtures.AppsPath);
        Assert.Empty(cli.Stdout);
    }
}
