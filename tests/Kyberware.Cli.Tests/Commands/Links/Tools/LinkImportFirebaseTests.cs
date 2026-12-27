using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary><c>links import --from firebase</c>: the whole command with an export and a fake server.</summary>
public sealed class LinkImportFirebaseTests
{
    private const string AppsPath = "/api/v1/apps";

    private const string DeepLink = FirebaseTestSupport.DeepLink;

    [Fact]
    public async Task An_export_is_sent_as_bulk_rows()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli, LinkFixtures.AppObject(), LinkFixtures.AppObject("android", id: LinkFixtures.AndroidAppId, storeId: null));
        string file = cli.WriteFile("example.page.link.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/aBcD"),
                (FirebaseField.AndroidPackage, "com.example.shop"),
                (FirebaseField.AndroidFallback, "https://m.example.com/android?a=1&b=2"),
                (FirebaseField.IosBundleId, "com.example.shop"),
                (FirebaseField.AppStoreId, "123456789"),
                (FirebaseField.ItunesCt, "sale"),
                (FirebaseField.ForcedRedirect, "true"),
                (FirebaseField.DesktopFallback, "https://www.example.com/šaty"),
                (FirebaseField.SocialTitle, "Šaty"),
                (FirebaseField.SocialImage, "https://img.example.com/1.png"),
                (FirebaseField.UtmSource, "print"),
                (FirebaseField.UtmContent, "a, \"b\""),
                (FirebaseField.Archived, "false"),
                (FirebaseField.LinkName, "Dress"),
                (FirebaseField.CreatedAt, "2024-05-06")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/xyz"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "Firebase", "--domain", LinkFixtures.LinkHost, "--tag", "moved");

        Assert.Equal(ExitCodes.Success, exit);
        const string Common = "\"domain_id\":\"" + LinkFixtures.DomainId + "\",\"tags\":[\"moved\"]}}\n";
        Assert.Equal(
            "{\"ref\":\"https://example.page.link/aBcD\",\"link\":{\"slug\":\"abcd\",\"title\":\"Dress\",\"description\":\"Firebase Dynamic Link"
                + " https://example.page.link/aBcD, created 2024-05-06. Deep link: " + DeepLink + ".\",\"target_url\":\"https://www.example.com/šaty\","
                + "\"deeplink_path\":\"/product/42\",\"routing_rules\":["
                + "{\"id\":\"app-ios\",\"when\":{\"platform\":[\"ios\"]},\"then\":{\"action\":\"app_or_store\","
                + "\"store_url\":\"https://apps.apple.com/app/id123456789?ct=sale\",\"interstitial\":\"never\"}},"
                + "{\"id\":\"app-android\",\"when\":{\"platform\":[\"android\"]},\"then\":{\"action\":\"app_only\","
                + "\"url\":\"https://m.example.com/android?a=1&b=2\",\"interstitial\":\"auto\"}},"
                + "{\"id\":\"default\",\"then\":{\"action\":\"web\",\"url\":\"https://www.example.com/šaty\",\"interstitial\":\"auto\"}}],"
                + "\"og\":{\"title\":\"Šaty\",\"image_url\":\"https://img.example.com/1.png\"},"
                + "\"utm\":{\"utm_source\":\"print\",\"utm_content\":\"a, \\\"b\\\"\"}," + Common
                + "{\"ref\":\"https://example.page.link/xyz\",\"link\":{\"slug\":\"xyz\",\"description\":\"Firebase Dynamic Link"
                + " https://example.page.link/xyz.\",\"target_url\":\"" + DeepLink + "\"," + Common,
            Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)).Body);
        Assert.Empty(cli.StderrLines);
        Assert.Equal(
            [
                "· The address of 2 links changes. The report lists the old address as ref and the new one as short_url. Add --report <path> to keep it.",
                "· Batch 1 of 1: 2 rows, 2 created, 0 failed.",
                "✓ 2 links created.",
            ],
            cli.StdoutLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, AppsPath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_page_link_file_without_domain_is_refused_and_says_what_to_do()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(FirebaseTestSupport.Row()));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ The short links are on example.page.link, which is not a domain of this workspace.",
                "  Name the domain that will serve them with --domain <host>.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Custom_domains_of_the_workspace_need_no_domain_option_and_keep_their_addresses()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.Answer(HttpMethod.Get, ToolTestSupport.DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(
            LinkFixtures.DomainObject(),
            LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false)));
        cli.StdinBytes = Encoding.UTF8.GetBytes(FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://links.example.org/ABC")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://links.example.org/share/def")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://links.example.org/a/b/ghi")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://go.example.com/abc"))));

        int exit = await cli.RunAsync("links", "import", "-", "--from", "firebase", "--report", Path.Combine(cli.ScratchPath, "report.ndjson"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                ("abc", LinkFixtures.OtherDomainId), ("def", LinkFixtures.OtherDomainId), ("ghi", LinkFixtures.OtherDomainId),
                ("abc", LinkFixtures.DomainId),
            ],
            ToolTestSupport.BulkRows(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)))
                .Select(row => ((string)row["link"]!["slug"]!, (string)row["link"]!["domain_id"]!)));
        Assert.Equal(
            [
                "! 2 short links have a path before the slug (/share, /a/b). Kyberware serves a link only at https://links.example.org/<slug>."
                    + " Redirect the old addresses in your reverse proxy.",
            ],
            cli.StderrLines);
        Assert.Contains(
            "· The address of 2 links changes. The report lists the old address as ref and the new one as short_url.",
            cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Theory]
    [InlineData(1, "! 1 short link has a path before the slug (/p1). Kyberware serves a link only at https://go.example.com/<slug>."
        + " Redirect the old address in your reverse proxy.")]
    [InlineData(5, "! 5 short links have a path before the slug (/p1, /p2, /p3 and 2 more). Kyberware serves a link only at"
        + " https://go.example.com/<slug>. Redirect the old addresses in your reverse proxy.")]
    public async Task A_long_list_of_paths_is_shortened(int count, string expected)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        Dictionary<FirebaseField, string>[] rows = Enumerable.Range(1, count)
            .Select(i => FirebaseTestSupport.Row((FirebaseField.ShortLink, $"https://go.example.com/p{i}/link{i}")))
            .ToArray();

        int exit = await cli.RunAsync("links", "import", cli.WriteFile("links.csv", FirebaseTestSupport.Export(rows)), "--from", "firebase");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([expected], cli.StderrLines);
    }

    [Fact]
    public async Task Slugs_that_differ_only_in_case_are_refused_with_the_other_row()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/aBcD")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/share/good")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/x/abcd")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://other.page.link/abcd"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            ["https://example.page.link/share/good"],
            ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        const string Rule = " Kyberware ignores upper and lower case and the path before the slug. Keep only one of these rows.";
        List<JsonObject> results = Results(cli);
        Assert.Equal(["invalid", "created", "invalid", "invalid"], results.Select(result => (string)result["status"]!));
        Assert.Equal("The slug \"abcd\" is also the slug of row 4 (https://example.page.link/x/abcd)." + Rule, (string?)results[0]["detail"]);
        Assert.All(
            results.Skip(2),
            result => Assert.Equal("The slug \"abcd\" is also the slug of row 2 (https://example.page.link/aBcD)." + Rule, (string?)result["detail"]));

        // The whole address changes, so there is nothing to redirect on the old host.
        Assert.Equal("· The address of 1 link changes. The report lists the old address as ref and the new one as short_url."
            + " Add --report <path> to keep it.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task Archived_links_are_switched_off_unless_activate_archived_is_given()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string[] single = ["links", "import", cli.WriteFile("one.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.Archived, "1")))), "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--dry-run"];
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/old1"), (FirebaseField.Archived, "true")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/old2"), (FirebaseField.Archived, "Yes")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/live"))));
        string[] command = ["links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost];

        int off = await cli.RunAsync(command);

        Assert.Equal(ExitCodes.Success, off);
        Assert.Contains(
            "· 2 links are archived in Firebase and are imported switched off. Add --activate-archived to import them switched on.",
            cli.StdoutLines);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(single));
        Assert.Contains(
            "· 1 link is archived in Firebase and is imported switched off. Add --activate-archived to import it switched on.",
            cli.StdoutLines);

        cli.ClearOutput();
        int on = await cli.RunAsync([.. command, "--activate-archived"]);

        Assert.Equal(ExitCodes.Success, on);
        Assert.DoesNotContain("archived", cli.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            [false, false, null, null, null, null],
            cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)
                .SelectMany(ToolTestSupport.BulkRows)
                .Select(row => (bool?)row["link"]!["is_active"]));
    }

    [Fact]
    public async Task Values_without_a_place_are_counted_and_named_in_the_report()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/one"),
                (FirebaseField.IosMinimumVersion, "2.1"),
                (FirebaseField.IpadFallback, "https://m.example.com/ipad"),
                (FirebaseField.LinkName, "First")),
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/two"),
                (FirebaseField.IosMinimumVersion, "2.1"),
                (FirebaseField.LinkName, "Second"),
                (FirebaseField.SocialTitle, "Two")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/three"))));

        int exit = await cli.RunAsync(
            "links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--report", report, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        string?[] details =
        [
            "Not imported: iOS iPad fallback link (ipfl), iOS minimum version (imv).", "Not imported: iOS minimum version (imv).", null,
        ];
        Assert.Equal(details, Results(cli).Select(result => (string?)result["detail"]));
        Assert.Equal(details, File.ReadAllLines(report).Select(line => (string?)JsonNode.Parse(line)!["detail"]));
        Assert.All(Results(cli), result => Assert.Equal("created", (string?)result["status"]));
        Assert.Equal(
            [
                "! Not imported, because the new links have no place for them: iOS minimum version (imv) in 2 rows,"
                    + " iOS iPad fallback link (ipfl) in 1 row.",
                "! 1 link has a name but no social title. Link previews show the name.",
                "· The address of 3 links changes. The report lists the old address as ref and the new one as short_url.",
                "· Batch 1 of 1: 3 rows, 3 created, 0 failed.",
                "· Report written to " + report + ".",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task The_reason_of_a_refused_row_is_not_hidden_by_its_note()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse(
            [ToolTestSupport.Failed(FirebaseTestSupport.ShortLink, "slug-taken", "That slug is already in use on this domain.")]));
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.IosMinimumVersion, "3"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        JsonObject result = Assert.Single(Results(cli));
        Assert.Equal(("failed", "That slug is already in use on this domain."), ((string?)result["status"], (string?)result["detail"]));
    }

    [Fact]
    public async Task A_link_found_after_a_stop_keeps_the_names_of_its_lost_values()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerBrokenBulk(cli);
        AnswerLinks(cli, MovedLink("abcd", "2002", FirebaseTestSupport.ShortLink));
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.IosMinimumVersion, "3"))));

        int exit = await cli.RunAsync(
            "links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--report", report, "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        const string Expected = "Found on the server after the import stopped. Not imported: iOS minimum version (imv).";
        JsonObject result = Assert.Single(Results(cli));
        Assert.Equal(("created", "2002", Expected), ((string?)result["status"], (string?)result["id"], (string?)result["detail"]));
        Assert.Equal(Expected, (string?)Assert.Single(ReportLines(report))["detail"]);
    }

    [Fact]
    public async Task The_columns_that_differ_from_the_guide_are_named_first()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string[] names = [.. FirebaseTestSupport.DocumentedNames.Where(name => name != "iOS minimum version (imv)"), "Clicks\u202E"];
        string[] values = [.. names.Select((_, i) => i switch { 0 => "https://example.page.link/abcd", 1 => DeepLink, _ => string.Empty })];
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Record(names) + "\n" + FirebaseTestSupport.Record(values) + "\n");

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! Unknown columns ignored: Clicks\uFFFD.", "! The file has no column for: iOS minimum version (imv)."],
            cli.StderrLines);
    }

    [Fact]
    public async Task An_app_that_is_missing_or_not_paired_is_a_warning()
    {
        using CliHarness cli = new();
        JsonObject unpaired = LinkFixtures.AppObject(bundleId: "com.example.Shop", domainId: LinkFixtures.OtherDomainId);
        unpaired["custom_scheme"] = "old";
        await SetUpAsync(cli, unpaired);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/one"),
                (FirebaseField.IosBundleId, "com.example.shop"),
                (FirebaseField.IosCustomScheme, "shop"),
                (FirebaseField.AndroidPackage, "com.example.shop")),
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/two"),
                (FirebaseField.IosBundleId, "com.example.lite"),
                (FirebaseField.IosCustomScheme, "lite"),
                (FirebaseField.AndroidPackage, "com.example.shop")),
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/three"),
                (FirebaseField.IosBundleId, "com.example.shop"),
                (FirebaseField.IosCustomScheme, "OLD"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Not imported, because the new links have no place for them: iOS custom scheme (ius) in 1 row.",
                "! App com.example.Shop (ios) is not paired with go.example.com, so that domain does not open it. Pair them with"
                    + " `kyberware apps edit ios:com.example.Shop --add-domain go.example.com`.",
                "! The links name the URL scheme shop for the iOS app com.example.Shop, but the app has the scheme old in this workspace."
                    + " Set it with `kyberware apps edit com.example.Shop --custom-scheme shop`.",
                "! The Android app com.example.shop is not registered in this workspace, so its links do not open the app. Register it with"
                    + " `kyberware apps add android com.example.shop --fingerprint <sha256> --domain go.example.com`.",
                "! The iOS app com.example.lite is not registered in this workspace, so its links do not open the app. Register it with"
                    + " `kyberware apps add ios com.example.lite --team-id <team-id> --custom-scheme lite --domain go.example.com`.",
            ],
            cli.StderrLines);
        Assert.Contains("✓ 3 links created.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_suggested_command_never_holds_an_invalid_name_of_the_file()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli, LinkFixtures.AppObject());
        const string Hostile = "shop`; rm -rf ~\u202E";
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/one"),
                (FirebaseField.IosBundleId, "com.example.shop"),
                (FirebaseField.IosCustomScheme, Hostile)),
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/two"),
                (FirebaseField.IosBundleId, "com.example.lite"),
                (FirebaseField.IosCustomScheme, Hostile)),
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/three"),
                (FirebaseField.AndroidPackage, "com.example.shop;id"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "! Not imported, because the new links have no place for them: iOS custom scheme (ius) in 1 row.",
                "! The links name the URL scheme shop`; rm -rf ~\uFFFD for the iOS app com.example.shop, but the app has none in this workspace.",
                "! The iOS app com.example.lite is not registered in this workspace, so its links do not open the app. Register it with"
                    + " `kyberware apps add ios com.example.lite --team-id <team-id> --domain go.example.com`.",
                "! 1 row is not valid and was not sent.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_key_without_apps_read_imports_with_a_warning()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerStatus(AppsPath, HttpStatusCode.Forbidden);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.IosBundleId, "com.example.shop"), (FirebaseField.IosCustomScheme, "shop"), (FirebaseField.AppStoreId, "7"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! This API key lacks the apps:read scope, so the apps of the links were not checked.",
                "! Not imported, because the new links have no place for them: iOS custom scheme (ius) in 1 row.",
            ],
            cli.StderrLines);
        JsonObject row = Assert.Single(ToolTestSupport.BulkRows(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        Assert.Equal("https://apps.apple.com/app/id7", (string?)row["link"]!["routing_rules"]![0]!["then"]!["store_url"]);
    }

    [Fact]
    public async Task A_domain_named_by_its_id_needs_no_scope_to_list_domains()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli, LinkFixtures.AppObject(domainId: LinkFixtures.OtherDomainId));
        cli.Answer(HttpMethod.Get, ToolTestSupport.DomainsPath, HttpStatusCode.Forbidden, "{}", "application/problem+json");
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.IosBundleId, "com.example.shop"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.DomainId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! App com.example.shop (ios) is not paired with " + LinkFixtures.DomainId + ", so that domain does not open it. Pair them with"
                    + " `kyberware apps edit ios:com.example.shop --add-domain " + LinkFixtures.DomainId + "`.",
            ],
            cli.StderrLines);
        Assert.Equal(["· Batch 1 of 1: 1 row, 1 created, 0 failed.", "✓ 1 link created."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_dry_run_shows_the_same_notices_and_sends_nothing()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row(
                (FirebaseField.ShortLink, "https://example.page.link/download"),
                (FirebaseField.IosBundleId, "com.example.shop"),
                (FirebaseField.IosMinimumVersion, "3"),
                (FirebaseField.Archived, "1")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/ab"))));
        string[] command = ["links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--json"];

        int dry = await cli.RunAsync([.. command, "--dry-run"]);

        Assert.Equal(ExitCodes.InvalidData, dry);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        List<JsonObject> results = Results(cli);
        Assert.Equal(("valid", "Not imported: iOS minimum version (imv)."), ((string?)results[0]["status"], (string?)results[0]["detail"]));
        Assert.Equal(("invalid", "A custom slug must be 3 to 64 characters."), ((string?)results[1]["status"], (string?)results[1]["detail"]));
        string[] notices = cli.StderrLines;
        Assert.Equal(4, notices.Length);

        cli.ClearOutput();
        _ = await cli.RunAsync(command);

        // The report of a dry run has no new address, so the last notice says which report has it.
        Assert.Equal(notices[..3], cli.StderrLines.Take(3));
        Assert.Equal(
            "· The address of 2 links changes. When you import the file with --report <path>, the report lists the old address as ref"
                + " and the new one as short_url.",
            notices[3]);
        Assert.Equal(
            "· The address of 2 links changes. The report lists the old address as ref and the new one as short_url."
                + " Add --report <path> to keep it.",
            cli.StderrLines[3]);
    }

    [Fact]
    public async Task Resume_with_a_newer_export_in_another_order_sends_only_the_new_links()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        Dictionary<FirebaseField, string> first = FirebaseTestSupport.Row(
            (FirebaseField.ShortLink, "https://example.page.link/one"), (FirebaseField.IosMinimumVersion, "3"));
        Dictionary<FirebaseField, string> second = FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/two"));
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");
        string[] options = ["--from", "firebase", "--domain", LinkFixtures.LinkHost, "--json"];

        Assert.Equal(ExitCodes.Success, await cli.RunAsync(
            ["links", "import", cli.WriteFile("old.csv", FirebaseTestSupport.Export(first, second)), .. options, "--report", report]));
        cli.ClearOutput();
        cli.Requests.Clear();
        string newer = cli.WriteFile("new.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/TWO")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/three")),
            second,
            first));

        int exit = await cli.RunAsync(["links", "import", newer, .. options, "--resume", report]);

        // The link /TWO is new in Firebase, but its slug is the one of /two, which exists already.
        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            ["https://example.page.link/three"],
            ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        List<JsonObject> results = Results(cli);
        Assert.Equal(["invalid", "created", "skipped", "skipped"], results.Select(result => (string)result["status"]!));
        Assert.StartsWith("The slug \"two\" is also the slug of row 4 (https://example.page.link/two).", (string?)results[0]["detail"], StringComparison.Ordinal);
        Assert.Equal("https://go.example.com/one", (string?)results[3]["short_url"]);
        Assert.Equal("Not imported: iOS minimum version (imv).", (string?)results[3]["detail"]);
        Assert.DoesNotContain(cli.StderrLines, line => line.StartsWith("! Not imported", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_repeats_what_the_earlier_report_says_about_a_link(bool registeredFirst)
    {
        // Without an App Store id, a forced redirect has a place only with the store page of the registered app. The
        // app leaves the workspace or comes to it between the runs, but the first link stays as the first run made it.
        using CliHarness cli = new();
        await SetUpAsync(cli);
        Dictionary<FirebaseField, string> Row(string slug) => FirebaseTestSupport.Row(
            (FirebaseField.ShortLink, "https://example.page.link/" + slug),
            (FirebaseField.IosBundleId, "com.example.shop"),
            (FirebaseField.ForcedRedirect, "1"));
        void Register(bool registered) =>
            cli.Answer(AppsPath, HttpStatusCode.OK, LinkFixtures.Apps(registered ? [LinkFixtures.AppObject()] : []));
        string? Detail(bool registered) => registered ? null : "Not imported: Enable forced redirect? (efr).";
        string first = Path.Combine(cli.ScratchPath, "first.ndjson");
        string second = Path.Combine(cli.ScratchPath, "second.ndjson");
        string[] options = ["--from", "firebase", "--domain", LinkFixtures.LinkHost];

        Register(registeredFirst);
        string old = cli.WriteFile("old.csv", FirebaseTestSupport.Export(Row("one")));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(["links", "import", old, .. options, "--report", first]));
        Register(!registeredFirst);
        string newer = cli.WriteFile("new.csv", FirebaseTestSupport.Export(Row("one"), Row("two")));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(["links", "import", newer, .. options, "--resume", first, "--report", second]));

        Assert.Equal([("created", Detail(registeredFirst))], ReportLines(first).Select(StatusAndDetail));
        Assert.Equal([("skipped", Detail(registeredFirst)), ("created", Detail(!registeredFirst))], ReportLines(second).Select(StatusAndDetail));
    }

    [Fact]
    public async Task Resume_looks_for_the_links_of_rows_with_an_unknown_result()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerBrokenBulk(cli);
        cli.AnswerStatus(ToolTestSupport.LinksPath, HttpStatusCode.ServiceUnavailable);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/oNe"), (FirebaseField.IosMinimumVersion, "3")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/two")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/three")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/four"))));
        string first = Path.Combine(cli.ScratchPath, "first.ndjson");
        string second = Path.Combine(cli.ScratchPath, "second.ndjson");
        string[] command = ["links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost];

        Assert.Equal(ExitCodes.ServerError, await cli.RunAsync([.. command, "--batch-size", "3", "--report", first]));
        Assert.Equal(["unknown", "unknown", "unknown", "not_sent"], ReportLines(first).Select(line => (string?)line["status"]));

        // The server is back. It has made /one. The link /two of the workspace was there before and has nothing to do with Firebase.
        JsonObject own = LinkFixtures.LinkObject("two", "3003");
        own["description"] = "Firebase Dynamic Link https://other.page.link/two.";
        AnswerLinks(cli, MovedLink("one", "2002", "https://example.page.link/oNe"), own);
        ToolTestSupport.AnswerBulkCreated(cli);
        cli.ClearOutput();
        cli.Requests.Clear();
        int exit = await cli.RunAsync([.. command, "--resume", first, "--report", second]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["https://example.page.link/two", "https://example.page.link/three", "https://example.page.link/four"],
            ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        Assert.Equal(
            ["?search=one", "?search=two", "?search=three"],
            cli.RequestsTo(HttpMethod.Get, ToolTestSupport.LinksPath).Select(request => request.Uri.Query.Split('&')[0]));
        List<JsonObject> lines = ReportLines(second);
        Assert.Equal(["skipped", "created", "created", "created"], lines.Select(line => (string?)line["status"]));
        Assert.Equal(("2002", "https://go.example.com/one"), ((string?)lines[0]["id"], (string?)lines[0]["short_url"]));
        Assert.Equal("Found on the server after the import stopped. Not imported: iOS minimum version (imv).", (string?)lines[0]["detail"]);
        Assert.Contains("· Looking for the links of 3 rows with an unknown result.", cli.StdoutLines);
        Assert.Contains("· 1 row was created by the earlier import and skipped.", cli.StdoutLines);
    }

    [Fact]
    public async Task Resume_waits_for_the_minute_of_the_server_when_the_lookups_meet_the_rate_limit()
    {
        // Each lookup is one request, so more than 600 of them always meet the limit. If the command stopped there, it would
        // write no report, and the next run would stop at the same row.
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Get,
            ToolTestSupport.LinksPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([])),
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(50)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([])));
        string earlier = cli.WriteFile(
            "earlier.ndjson",
            "{\"row\":2,\"ref\":\"https://example.page.link/one\",\"status\":\"unknown\"}\n"
                + "{\"row\":3,\"ref\":\"https://example.page.link/two\",\"status\":\"unknown\"}\n");
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/one")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/two"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--resume", earlier);

        Assert.True(exit == ExitCodes.Success, cli.Stderr);
        Assert.Equal([TimeSpan.FromSeconds(50)], cli.Delays);
        Assert.Equal(
            ["?search=one", "?search=two", "?search=two"],
            cli.RequestsTo(HttpMethod.Get, ToolTestSupport.LinksPath).Select(request => request.Uri.Query.Split('&')[0]));
        Assert.Equal(2, ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))).Count);
    }

    [Fact]
    public async Task Resume_with_a_key_that_may_not_read_links_sends_the_rows_again_with_a_warning()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerStatus(ToolTestSupport.LinksPath, HttpStatusCode.Forbidden);
        string earlier = cli.WriteFile(
            "earlier.ndjson",
            "{\"row\":2,\"ref\":\"https://example.page.link/one\",\"status\":\"unknown\"}\n"
                + "{\"row\":3,\"ref\":\"https://example.page.link/two\",\"status\":\"unknown\"}\n");
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/one")),
            FirebaseTestSupport.Row((FirebaseField.ShortLink, "https://example.page.link/two"))));

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--domain", LinkFixtures.LinkHost, "--resume", earlier);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! This API key lacks the links:read scope, so the links of the rows with an unknown result were not looked up."],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, ToolTestSupport.LinksPath));
        Assert.Equal(2, ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))).Count);
    }

    [Fact]
    public async Task The_resume_hint_repeats_the_firebase_options()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        AnswerBrokenBulk(cli);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export(
            FirebaseTestSupport.Row((FirebaseField.IosMinimumVersion, "3"))));
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync(
            "links", "import", file, "--from", "firebase", "--activate-archived", "--domain", LinkFixtures.LinkHost, "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "Continue with `kyberware links import " + LinkImportCommand.Quote(file) + " --from firebase --activate-archived --domain "
                + LinkFixtures.LinkHost + " --resume " + LinkImportCommand.Quote(report) + "`.",
            cli.Stderr,
            StringComparison.Ordinal);

        // The reason of the row stands alone: nobody knows yet whether there is a link that lost a value.
        Assert.Equal(
            ("unknown", "The server's answer broke off before this row, so it may have been created."),
            StatusAndDetail(Assert.Single(ReportLines(report))));

        // The command looks for the link itself, so nobody has to do it first.
        Assert.Contains("! 1 row has an unknown result: it may have been created.", cli.StderrLines);
    }

    [Theory]
    [InlineData(new[] { "--from", "branch" }, "--from must be firebase.")]
    [InlineData(new[] { "--from", "" }, "--from must be firebase.")]
    [InlineData(new[] { "--activate-archived" }, "--activate-archived needs --from firebase.")]
    [InlineData(new[] { "--from", "firebase", "--format", "ndjson" }, "--from firebase reads a CSV file; leave out --format.")]
    public async Task Options_that_do_not_fit_are_refused_before_any_request(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["links", "import", "links.csv", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_export_without_links_holds_no_rows()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", FirebaseTestSupport.Export());

        int exit = await cli.RunAsync("links", "import", file, "--from", "firebase", "--format", "csv");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + file + " holds no rows to import.", cli.StderrLines[0]);
    }

    /// <summary>Signs in and answers the domain list, the app list and every bulk request.</summary>
    private static async Task SetUpAsync(CliHarness cli, params JsonObject[] apps)
    {
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
        cli.Answer(AppsPath, HttpStatusCode.OK, LinkFixtures.Apps(apps));
    }

    /// <summary>Lets every bulk request break off before the first result.</summary>
    private static void AnswerBrokenBulk(CliHarness cli) =>
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));

    /// <summary>Answers a search for a slug with those of the links that have it.</summary>
    private static void AnswerLinks(CliHarness cli, params JsonObject[] links) =>
        cli.AnswerWith(HttpMethod.Get, ToolTestSupport.LinksPath, request => CliHarness.JsonResponse(
            HttpStatusCode.OK,
            LinkFixtures.Page(links
                .Where(link => request.RequestUri!.Query.Contains("search=" + (string)link["slug"]! + "&", StringComparison.Ordinal))
                .Select(link => (JsonObject)link.DeepClone()))));

    /// <summary>A link on the server that an import has just made from a Dynamic Link.</summary>
    private static JsonObject MovedLink(string slug, string id, string shortLink)
    {
        JsonObject link = LinkFixtures.LinkObject(slug, id);
        link["description"] = "Firebase Dynamic Link " + shortLink + ", created 2024-05-06.";
        link["created_at"] = "2026-12-01T12:00:00+00:00";
        return link;
    }

    private static List<JsonObject> ReportLines(string path) =>
        File.ReadAllLines(path).Select(line => Assert.IsType<JsonObject>(JsonNode.Parse(line))).ToList();

    private static (string? Status, string? Detail) StatusAndDetail(JsonObject result) => ((string?)result["status"], (string?)result["detail"]);

    private static List<JsonObject> Results(CliHarness cli) =>
        Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Select(item => Assert.IsType<JsonObject>(item)).ToList();
}
