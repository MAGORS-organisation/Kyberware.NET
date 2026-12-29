using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppAddTests
{
    private const string Paired = "· Paired with go.example.com.";

    private const string Next = "· Next: `kyberware domains verify go.example.com` checks the app association file.";

    private const string FingerprintNote =
        "· The fingerprint must belong to the app signing key from Play Console (Protected with Play, Play app signing), not to your upload key.";

    public static TheoryData<string[], string> UsageErrors => new()
    {
        { ["windows", "com.example.shop"], "The platform must be ios or android." },
        {
            ["ios", "shop"],
            "\"shop\" is not an iOS bundle id. It looks like com.example.shop: letters, digits and hyphens in parts joined by dots."
        },
        {
            ["android", "1shop.example", "--team-id", "ABCDE12345"],
            "\"1shop.example\" is not an Android package name. It looks like com.example.shop: parts that start with a letter, joined by dots."
        },
        { ["ios", "com.example.shop"], "iOS apps need the Apple team id. Add --team-id, for example --team-id ABCDE12345." },
        { ["ios", "com.example.shop", "--team-id", " "], "iOS apps need the Apple team id. Add --team-id, for example --team-id ABCDE12345." },
        { ["android", "com.example.shop", "--team-id", "ABCDE12345"], "--team-id is for iOS apps." },
        { ["android", "com.example.shop", "--app-clip", "com.example.shop.clip"], "--app-clip is for iOS apps." },
        {
            ["ios", "com.example.shop", "--team-id", "abc", "--fingerprint", WorkspaceFixtures.FingerprintHex],
            "--fingerprint is for Android apps."
        },
        {
            ["ios", "com.example.shop", "--team-id", "abc"],
            "\"abc\" is not an Apple team id. It has 10 letters and digits, for example ABCDE12345; developer.apple.com shows it under Membership."
        },
        {
            ["android", "com.example.shop", "--fingerprint", "12:34"],
            "\"12:34\" is not a SHA-256 fingerprint. It has 64 hexadecimal digits, with or without colons."
        },
        {
            ["ios", "com.example.shop", "--team-id", "ABCDE12345", "--domain", "go.example.com", "--no-domain"],
            "Use either --domain or --no-domain, not both."
        },
        { ["ios", "com.example.shop", "--team-id", "ABCDE12345", "--domain", ""], "Name the domain, for example go.example.com." },
    };

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public async Task Every_value_is_checked_in_order_before_any_request(string[] arguments, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["apps", "add", .. arguments]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_ios_app_is_registered_and_paired_with_the_default_domain()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.AppsPath, HttpStatusCode.Created, WorkspaceFixtures.IosAppObject().ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "IOS", " com.example.shop ", "--team-id", "abcde12345", "--store-id", "123456789");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath));
        AppTestData.AssertBody(
            """
            {"platform":"ios","bundle_id":"com.example.shop","team_id":"ABCDE12345","cert_fingerprints":[],"store_id":"123456789",
             "domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}
            """,
            post);
        AppTestData.AssertFreshKey(post);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        Assert.Equal(["✓ App registered: iOS · com.example.shop.", Paired, Next], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task An_android_app_sends_its_fingerprints_in_the_stored_form_and_gets_the_upload_key_note()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.AndroidAppObject(domainIds: []).ToJsonString());

        int exit = await cli.RunAsync(
            "apps", "add", "android", "com.example.shop",
            "--fingerprint", WorkspaceFixtures.FingerprintHex + "," + WorkspaceFixtures.Fingerprint.ToLowerInvariant(),
            "--custom-scheme", "Shop",
            "--no-domain");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            """
            {"platform":"android","bundle_id":"com.example.shop","custom_scheme":"Shop","domain_ids":[],
             "cert_fingerprints":["14:6D:E9:83:C5:73:06:50:D8:EE:B9:95:2F:34:FC:64:16:A0:83:42:E6:1D:BE:A8:8A:04:96:B2:3F:CF:44:E5"]}
            """,
            Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)));
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        Assert.Equal(["✓ App registered: Android · com.example.shop.", FingerprintNote], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Domain_hosts_are_looked_up_and_ids_are_sent_as_they_are()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId]).ToJsonString());

        int exit = await cli.RunAsync(
            "apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345",
            "--domain", "https://GO.example.com/", "--domain", WorkspaceFixtures.OtherDomainId + ",go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)).Body!)!;
        Assert.Equal(
            """["0193a7c2-0000-7000-8000-00000000d001","0193a7c2-0000-7000-8000-00000000d002"]""",
            body["domain_ids"]!.ToJsonString());
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        Assert.Equal("· Paired with go.example.com, links.example.org.", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task A_domain_id_alone_still_shows_its_host()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId]).ToJsonString());

        int exit = await cli.RunAsync(
            "apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--domain", WorkspaceFixtures.OtherDomainId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ App registered: iOS · com.example.shop.",
                "· Paired with links.example.org.",
                "· Next: `kyberware domains verify links.example.org` checks the app association file.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task The_only_domain_is_paired_although_it_is_not_the_default()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject(isDefault: false));
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.AppsPath, HttpStatusCode.Created, WorkspaceFixtures.IosAppObject().ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)).Body!)!;
        Assert.Equal("[\"" + WorkspaceFixtures.DomainId + "\"]", body["domain_ids"]!.ToJsonString());
        Assert.Equal(["✓ App registered: iOS · com.example.shop.", Paired, Next], cli.StdoutLines);
    }

    [Fact]
    public async Task Without_a_domain_the_app_is_registered_unpaired_with_a_note()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli);
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(domainIds: []).ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--store-id", "123456789");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)).Body!)!;
        Assert.Equal("[]", body["domain_ids"]!.ToJsonString());
        Assert.Equal(
            [
                "✓ App registered: iOS · com.example.shop.",
                "· There is no domain yet. Pair the app once you add one: `kyberware apps edit ios:com.example.shop --add-domain <host>`",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Several_domains_without_a_default_leave_the_app_unpaired_with_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(isDefault: false),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(domainIds: []).ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)).Body!)!;
        Assert.Equal("[]", body["domain_ids"]!.ToJsonString());
        Assert.Equal(["✓ App registered: iOS · com.example.shop."], cli.StdoutLines);
        Assert.Equal(
            [
                "! Several domains and none is the default, so the app was not paired. Pair it with `kyberware apps edit"
                    + " ios:com.example.shop --add-domain <host>`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_domains_registers_the_app_unpaired_with_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(domainIds: []).ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        Assert.Equal(
            [
                "! This key may not read domains, so the app was not paired with one. Pair it with `kyberware apps edit"
                    + " ios:com.example.shop --add-domain <host>`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_domain_host_needs_a_key_that_may_read_domains()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync(
            "apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--domain", "go.example.com", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadDomainsError, "GET " + WorkspaceFixtures.DomainsPath);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath));
    }

    [Fact]
    public async Task A_domain_id_that_the_server_does_not_know_is_not_found_as_an_unknown_host_is()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        const string Unknown = "0193a7c2-0000-7000-8000-00000000d0ff";
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ => AppTestData.UnknownDomain(1));

        int exit = await cli.RunAsync(
            "apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--domain", WorkspaceFixtures.DomainId + "," + Unknown);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ There is no domain with the id " + Unknown + ".", "  `kyberware domains list` shows the domains."],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task The_warnings_of_the_server_are_shown()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.AndroidAppObject(fingerprints: [], domainIds: [], warnings: [WorkspaceFixtures.NoFingerprintWarning]).ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "android", "com.example.shop", "--no-domain");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            """{"platform":"android","bundle_id":"com.example.shop","cert_fingerprints":[],"domain_ids":[]}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)));
        Assert.Equal(["✓ App registered: Android · com.example.shop."], cli.StdoutLines);
        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], cli.StderrLines);
    }

    [Fact]
    public async Task An_ios_app_without_a_store_page_is_told_how_to_set_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            WorkspaceFixtures.IosAppObject(storeId: null, domainIds: []).ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--no-domain");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                    + " Set one with `kyberware apps edit ios:com.example.shop --store-url <url>`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task An_app_that_is_already_registered_gets_a_hint_that_names_it_and_not_the_server_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.Conflict,
                "app-taken",
                "An application with this platform and bundle identifier already exists in this tenant. "
                    + "Update that registration instead of adding a second one."));

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--no-domain");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ An app with this platform and bundle identifier is already registered in this workspace.",
                "  Change the existing app with `kyberware apps edit ios:com.example.shop` instead of adding a second one.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_domain_that_is_full_shows_the_detail_of_the_server_and_the_command_that_makes_room()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ => AppTestData.DomainFull());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(AppTestData.DomainFullError, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Post, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--no-domain", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "POST " + WorkspaceFixtures.AppsPath);
    }

    [Fact]
    public async Task Json_prints_the_registered_app_and_keeps_the_notes_on_standard_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.AppsPath, HttpStatusCode.Created, WorkspaceFixtures.IosAppObject().ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode app = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.IosAppId, app["id"]!.GetValue<string>());
        Assert.Equal(["✓ App registered: iOS · com.example.shop.", Paired, Next], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_prints_one_row_with_the_hosts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.AppsPath, HttpStatusCode.Created, WorkspaceFixtures.IosAppObject().ToJsonString());

        int exit = await cli.RunAsync("apps", "add", "ios", "com.example.shop", "--team-id", "ABCDE12345", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.StdoutLines.Length);
        Assert.Equal(
            WorkspaceFixtures.IosAppId + ",ios,com.example.shop,ABCDE12345,123456789,,,,go.example.com,,0,2026-11-02T10:00:00.0000000+00:00",
            cli.StdoutLines[1]);
    }
}
