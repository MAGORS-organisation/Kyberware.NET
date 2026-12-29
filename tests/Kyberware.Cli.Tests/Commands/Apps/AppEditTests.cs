using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppEditTests
{
    private const string FingerprintNote =
        "· The fingerprint must belong to the app signing key from Play Console (Protected with Play, Play app signing), not to your upload key.";

    private const string UnknownDomainId = "0193a7c2-0000-7000-8000-00000000d0ff";

    private static readonly string IosPath = WorkspaceFixtures.AppPath();

    private static readonly string AndroidPath = WorkspaceFixtures.AppPath(WorkspaceFixtures.AndroidAppId);

    public static TheoryData<string, string[], string> PlatformMisuse => new()
    {
        { "com.example.shop", ["--fingerprints", WorkspaceFixtures.FingerprintHex], "--fingerprints is for Android apps." },
        { "com.example.shop", ["--add-fingerprint", WorkspaceFixtures.FingerprintHex], "--add-fingerprint is for Android apps." },
        { "com.example.shop", ["--remove-fingerprint", WorkspaceFixtures.FingerprintHex], "--remove-fingerprint is for Android apps." },
        { "com.example.shop", ["--play-signing-fingerprints", ""], "--play-signing-fingerprints is for Android apps." },
        { "com.example.news", ["--team-id", "ABCDE12345"], "--team-id is for iOS apps." },
        { "com.example.news", ["--team-id", ""], "--team-id is for iOS apps." },
        { "com.example.news", ["--app-clip", ""], "--app-clip is for iOS apps." },
    };

    public static TheoryData<string[], string> Exclusives => new()
    {
        { ["--fingerprints", "", "--add-fingerprint", WorkspaceFixtures.FingerprintHex], "Use either --fingerprints or --add-fingerprint, not both." },
        { ["--fingerprints", "", "--remove-fingerprint", WorkspaceFixtures.FingerprintHex], "Use either --fingerprints or --remove-fingerprint, not both." },
        { ["--domains", "", "--add-domain", "go.example.com"], "Use either --domains or --add-domain, not both." },
        { ["--domains", "", "--remove-domain", "go.example.com"], "Use either --domains or --remove-domain, not both." },
    };

    [Fact]
    public async Task Only_the_given_member_is_sent_and_named()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(storeUrl: WorkspaceFixtures.AppStoreUrl)));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--store-url", " " + WorkspaceFixtures.AppStoreUrl + " ");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest patch = Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath));
        AppTestData.AssertBody("""{"store_url":"https://apps.apple.com/app/id123456789"}""", patch);
        AppTestData.AssertFreshKey(patch);
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: store URL."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_store_url_hint_of_the_routing_rules_works_as_written()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.AnswerApp(cli, WorkspaceFixtures.IosAppObject(storeId: null));
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(storeId: null, storeUrl: WorkspaceFixtures.AppStoreUrl)));

        int exit = await cli.RunAsync("apps", "edit", WorkspaceFixtures.IosAppId, "--store-url", WorkspaceFixtures.AppStoreUrl);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], cli.Requests.Select(request => request.Method).ToArray());
        AppTestData.AssertBody("""{"store_url":"https://apps.apple.com/app/id123456789"}""", cli.Requests[1]);
        Assert.Equal(["✓ App ios:com.example.shop updated.", "· Changed: store URL."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task An_empty_value_clears_a_member_and_problems_of_the_result_are_reported()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(customScheme: "shop", appClip: "com.example.shop.clip"));
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(storeId: null)));

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop", "--store-id", "", "--custom-scheme", "", "--app-clip", "");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            """{"store_id":"","custom_scheme":"","app_clip_bundle_id":""}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath)));
        Assert.Equal(
            ["✓ App com.example.shop updated.", "· Changed: store id, custom scheme, App Clip."],
            cli.StdoutLines);
        Assert.Equal(
            [
                "! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                    + " Set one with `kyberware apps edit com.example.shop --store-url <url>`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task The_changed_members_are_named_in_a_fixed_order()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject()));

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop",
            "--app-clip", "com.example.shop.clip", "--store-url", WorkspaceFixtures.AppStoreUrl, "--team-id", "fghij67890");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            """
            {"team_id":"FGHIJ67890","store_url":"https://apps.apple.com/app/id123456789",
             "app_clip_bundle_id":"com.example.shop.clip"}
            """,
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath)));
        Assert.Equal("· Changed: team id, store URL, App Clip.", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task The_team_id_of_an_ios_app_cannot_be_cleared()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--team-id", "");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ An iOS app needs its Apple team id; it cannot be cleared."], cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_team_id_is_checked_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--team-id", "ABC");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.StartsWith("✗ \"ABC\" is not an Apple team id.", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [MemberData(nameof(PlatformMisuse))]
    public async Task An_option_of_the_other_platform_is_refused_without_a_change(string app, string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject("com.example.news"),
            WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync(["apps", "edit", app, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Theory]
    [MemberData(nameof(Exclusives))]
    public async Task A_replacement_list_excludes_adding_and_removing(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["apps", "edit", "com.example.shop", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_an_option_there_is_nothing_to_change()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Nothing to change. Name at least one option, for example --store-url."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Values_the_app_already_has_save_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(customScheme: "shop"));
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop",
            "--store-id", " 123456789 ", "--custom-scheme", "SHOP", "--store-url", "", "--team-id", "abcde12345", "--add-domain", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, IosPath));
        Assert.Equal(["· App com.example.shop already has these values, so nothing was saved."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Saving_nothing_still_prints_the_app_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--store-id", "123456789", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, IosPath));
        Assert.Equal(WorkspaceFixtures.IosAppId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Equal(["· App com.example.shop already has these values, so nothing was saved."], cli.StderrLines);
    }

    [Fact]
    public async Task Adding_a_fingerprint_keeps_the_current_ones_and_adds_the_note()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.AndroidAppObject());
        cli.AnswerWith(
            HttpMethod.Patch,
            AndroidPath,
            AppTestData.Returning(WorkspaceFixtures.AndroidAppObject(fingerprints: [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint])));

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop",
            "--add-fingerprint", WorkspaceFixtures.OtherFingerprint.Replace(":", string.Empty, StringComparison.Ordinal).ToLowerInvariant()
                + "," + WorkspaceFixtures.FingerprintHex);

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, AndroidPath)).Body!)!;
        Assert.Equal(
            new JsonArray(WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint).ToJsonString(),
            body["cert_fingerprints"]!.ToJsonString());
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: fingerprints.", FingerprintNote], cli.StdoutLines);
    }

    [Fact]
    public async Task Removing_a_fingerprint_compares_it_in_the_stored_form()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.AndroidAppObject(fingerprints: [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint]));
        cli.AnswerWith(HttpMethod.Patch, AndroidPath, AppTestData.Returning(WorkspaceFixtures.AndroidAppObject(fingerprints: [WorkspaceFixtures.OtherFingerprint])));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--remove-fingerprint", WorkspaceFixtures.FingerprintHex);

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, AndroidPath)).Body!)!;
        Assert.Equal(new JsonArray(WorkspaceFixtures.OtherFingerprint).ToJsonString(), body["cert_fingerprints"]!.ToJsonString());
    }

    [Fact]
    public async Task Empty_lists_clear_the_fingerprints_and_the_play_signing_fingerprints()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WithPlaySigning(WorkspaceFixtures.Fingerprint));
        cli.AnswerWith(
            HttpMethod.Patch,
            AndroidPath,
            AppTestData.Returning(WorkspaceFixtures.AndroidAppObject(fingerprints: [], warnings: [WorkspaceFixtures.NoFingerprintWarning])));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--fingerprints", "", "--play-signing-fingerprints", "");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            """{"cert_fingerprints":[],"play_signing_fingerprints":[]}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, AndroidPath)));
        Assert.Equal(
            ["✓ App com.example.shop updated.", "· Changed: fingerprints, Play signing fingerprints."],
            cli.StdoutLines);
        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], cli.StderrLines);
    }

    [Fact]
    public async Task Play_signing_fingerprints_replace_the_list_in_the_stored_form()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.AndroidAppObject());
        cli.AnswerWith(HttpMethod.Patch, AndroidPath, AppTestData.Returning(WorkspaceFixtures.AndroidAppObject()));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--play-signing-fingerprints", WorkspaceFixtures.FingerprintHex);

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            "{\"play_signing_fingerprints\":[\"" + WorkspaceFixtures.Fingerprint + "\"]}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, AndroidPath)));
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: Play signing fingerprints."], cli.StdoutLines);
    }

    [Fact]
    public async Task Play_signing_fingerprints_that_the_app_has_are_not_saved_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WithPlaySigning(WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint));

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop", "--play-signing-fingerprints", WorkspaceFixtures.OtherFingerprint + "," + WorkspaceFixtures.FingerprintHex);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, AndroidPath));
        Assert.Equal(["· App com.example.shop already has these values, so nothing was saved."], cli.StdoutLines);
    }

    /// <summary>The Android app with these Play signing fingerprints.</summary>
    private static JsonObject WithPlaySigning(params string[] fingerprints)
    {
        JsonObject app = WorkspaceFixtures.AndroidAppObject();
        app["play_signing_fingerprints"] = new JsonArray([.. fingerprints.Select(fingerprint => (JsonNode)fingerprint)]);

        return app;
    }

    [Fact]
    public async Task A_fingerprint_list_replaces_every_fingerprint()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.AndroidAppObject());
        cli.AnswerWith(
            HttpMethod.Patch,
            AndroidPath,
            AppTestData.Returning(WorkspaceFixtures.AndroidAppObject(fingerprints: [WorkspaceFixtures.OtherFingerprint])));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--fingerprints", WorkspaceFixtures.OtherFingerprint);

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            "{\"cert_fingerprints\":[\"" + WorkspaceFixtures.OtherFingerprint + "\"]}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, AndroidPath)));
        Assert.Equal(FingerprintNote, cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task Changing_the_store_of_an_android_app_has_no_fingerprint_note()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.AndroidAppObject());
        cli.AnswerWith(HttpMethod.Patch, AndroidPath, AppTestData.Returning(WorkspaceFixtures.AndroidAppObject()));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--store-id", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: store id."], cli.StdoutLines);
    }

    [Fact]
    public async Task Adding_a_domain_by_host_keeps_the_current_pairing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.AnswerWith(
            HttpMethod.Patch,
            IosPath,
            AppTestData.Returning(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId])));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--add-domain", "LINKS.example.org");

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            "{\"domain_ids\":[\"" + WorkspaceFixtures.DomainId + "\",\"" + WorkspaceFixtures.OtherDomainId + "\"]}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath)));
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: domains."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Removing_a_domain_runs_before_adding_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId]));
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId])));

        int exit = await cli.RunAsync(
            "apps", "edit", "com.example.shop",
            "--remove-domain", "go.example.com," + WorkspaceFixtures.OtherDomainId, "--add-domain", WorkspaceFixtures.OtherDomainId);

        Assert.Equal(ExitCodes.Success, exit);
        AppTestData.AssertBody(
            "{\"domain_ids\":[\"" + WorkspaceFixtures.OtherDomainId + "\"]}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath)));
    }

    [Fact]
    public async Task A_domain_list_replaces_the_pairing_and_an_empty_one_unpairs_the_app()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(domainIds: [])));

        int replaced = await cli.RunAsync("apps", "edit", "com.example.shop", "--domains", "links.example.org," + WorkspaceFixtures.DomainId);
        int cleared = await cli.RunAsync("apps", "edit", "com.example.shop", "--domains", "");

        Assert.Equal(ExitCodes.Success, replaced);
        Assert.Equal(ExitCodes.Success, cleared);
        List<CapturedRequest> patches = cli.RequestsTo(HttpMethod.Patch, IosPath);
        Assert.Equal(2, patches.Count);
        AppTestData.AssertBody(
            "{\"domain_ids\":[\"" + WorkspaceFixtures.OtherDomainId + "\",\"" + WorkspaceFixtures.DomainId + "\"]}",
            patches[0]);
        AppTestData.AssertBody("""{"domain_ids":[]}""", patches[1]);
    }

    [Fact]
    public async Task A_domain_id_that_the_server_does_not_know_is_not_found_as_an_unknown_host_is()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.AnswerWith(HttpMethod.Patch, IosPath, _ => AppTestData.UnknownDomain(1));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--add-domain", UnknownDomainId);

        Assert.Equal(ExitCodes.NotFound, exit);
        AppTestData.AssertBody(
            "{\"domain_ids\":[\"" + WorkspaceFixtures.DomainId + "\",\"" + UnknownDomainId + "\"]}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, IosPath)));
        Assert.Equal(
            ["✗ There is no domain with the id " + UnknownDomainId + ".", "  `kyberware domains list` shows the domains."],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_domain_that_is_full_shows_the_detail_of_the_server_and_the_command_that_makes_room()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(domainIds: []));
        cli.AnswerWith(HttpMethod.Patch, IosPath, _ => AppTestData.DomainFull());

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--add-domain", WorkspaceFixtures.DomainId);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(AppTestData.DomainFullError, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_domain_host_needs_a_key_that_may_read_domains()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--add-domain", "links.example.org");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ReadDomainsError);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Csv_prints_the_changed_app_as_one_row()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        cli.AnswerWith(HttpMethod.Patch, IosPath, AppTestData.Returning(WorkspaceFixtures.IosAppObject(customScheme: "shop")));

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--custom-scheme", "shop", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            WorkspaceFixtures.IosAppId + ",ios,com.example.shop,ABCDE12345,123456789,,shop,,go.example.com,,0,2026-11-02T10:00:00.0000000+00:00",
            cli.StdoutLines[1]);
        Assert.Equal(["✓ App com.example.shop updated.", "· Changed: custom scheme."], cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused_when_the_app_is_looked_up()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--store-id", "1", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "GET " + WorkspaceFixtures.AppsPath);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused_when_it_saves()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Patch, IosPath);

        int exit = await cli.RunAsync("apps", "edit", "com.example.shop", "--store-id", "1", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "PATCH " + IosPath);
    }
}
