using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>Step 4 of <c>kyberware setup</c>: the first link, its slug, its target and the rules that open the apps.</summary>
public sealed class SetupLinkStepTests
{
    private const string DefaultRule = """{"id":"default","then":{"action":"web","url":"https://shop.example.com/autumn","interstitial":"auto"}}""";

    private const string IosRule =
        """{"id":"app-ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","store_url":"https://apps.apple.com/app/id123456789","interstitial":"auto"}}""";

    private const string AndroidRule =
        """{"id":"app-android","when":{"platform":["android"]},"then":{"action":"app_or_store","store_url":"https://play.google.com/store/apps/details?id=com.example.shop","interstitial":"auto"}}""";

    private const string CorpIosRule =
        """{"id":"app-ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","store_url":"https://apps.corp.example/shop","interstitial":"auto"}}""";

    [Fact]
    public async Task A_taken_slug_asks_only_for_the_slug_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ =>
        {
            posts++;
            return posts == 1 ? CliHarness.ProblemResponse(HttpStatusCode.Conflict, "slug-taken") : workspace.CreateLink();
        });
        workspace.Answer(Target, "autumn", "autumn-2");
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([AddAppQuestion, CreateLinkQuestion, TargetQuestion, SlugQuestion, SlugQuestion], workspace.Questions);
        Assert.Equal(
            ["✗ That slug is already in use on this domain.", "  Choose a different slug or another domain."],
            workspace.Cli.StderrLines);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                DnsDone,
                AddAppLater,
                "✓ Link created: go.example.com/autumn-2",
                "· Try it: `kyberware links test autumn-2`",
            ],
            workspace.Cli.StdoutLines[..8]);
        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath);
        Assert.Equal(2, posted.Count);
        AssertBody(LinkBody("autumn", "[]"), posted[0]);
        AssertBody(LinkBody("autumn-2", "[]"), posted[1]);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_refused_target_asks_for_the_target_and_the_slug_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ =>
        {
            posts++;
            return posts == 1 ? CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "unsafe-target") : workspace.CreateLink();
        });
        workspace.Answer("http://10.0.0.1/admin", string.Empty, Target, "autumn");
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [AddAppQuestion, CreateLinkQuestion, TargetQuestion, SlugQuestion, TargetQuestion, SlugQuestion],
            workspace.Questions);
        Assert.Equal(
            [
                "✗ The server's URL safety policy refused the target URL.",
                "  Check the URL: malformed URLs, addresses on private networks and hosts with a bad reputation are refused.",
            ],
            workspace.Cli.StderrLines);
        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath);
        Assert.Equal(2, posted.Count);
        AssertBody(
            """{"domain_id":"0193a7c2-0000-7000-8000-00000000d001","target_url":"http://10.0.0.1/admin","routing_rules":[],"utm":{},"tags":[],"is_active":true}""",
            posted[0]);
        AssertBody(LinkBody("autumn", "[]"), posted[1]);
        Assert.Contains("✓ Link created: go.example.com/autumn", workspace.Cli.StdoutLines);
    }

    [Fact]
    public async Task The_link_opens_the_app_of_each_platform_before_the_default_rule()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.AndroidAppObject());
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [CreateLinkQuestion, TargetQuestion, SlugQuestion, OpenAppQuestion, AndroidSdkKeyQuestion, IosSdkKeyQuestion],
            workspace.Questions);
        Assert.Empty(workspace.Cli.StderrLines);
        AssertBody(
            LinkBody("autumn", "[" + IosRule + "," + AndroidRule + "," + DefaultRule + "]"),
            Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)));
    }

    [Fact]
    public async Task The_rule_of_a_platform_uses_its_first_app_paired_with_the_domain()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject("com.example.beta", WorkspaceFixtures.OtherAppId, storeId: "987654321", domainIds: []));
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody(
            LinkBody("autumn", "[" + IosRule + "," + DefaultRule + "]"),
            Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)));
    }

    [Fact]
    public async Task An_app_whose_rule_cannot_be_built_is_left_out_with_a_warning()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(storeId: null));
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, true, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                    + " Set one with `kyberware apps edit com.example.shop --store-url <url>`.",
                "! The iOS app com.example.shop has no store URL, so a rule cannot send visitors to the App Store. iOS visitors go to"
                    + " the target URL for now.",
            ],
            workspace.Cli.StderrLines);
        AssertBody(
            LinkBody("autumn", "[" + DefaultRule + "]"),
            Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)));
    }

    [Fact]
    public async Task A_store_url_the_server_refuses_leaves_out_that_app_rule_without_asking_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(storeUrl: "https://apps.corp.example/shop"));
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ =>
        {
            posts++;
            return posts == 1
                ? CliHarness.ProblemResponse(
                    HttpStatusCode.UnprocessableEntity,
                    "unsafe-target",
                    "The target was refused by the address check: The host resolves to a private network address.",
                    new Dictionary<string, string[]>
                    {
                        ["routing_rules[0].then.store_url"] = ["The host resolves to a private network address."],
                    })
                : workspace.CreateLink();
        });
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, true, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CreateLinkQuestion, TargetQuestion, SlugQuestion, OpenAppQuestion, IosSdkKeyQuestion], workspace.Questions);
        Assert.Equal(
            [
                "! The server refused the store URL of the iOS app com.example.shop: The host resolves to a private network address."
                    + " iOS visitors go to the target URL for now.",
            ],
            workspace.Cli.StderrLines);
        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath);
        Assert.Equal(2, posted.Count);
        AssertBody(LinkBody("autumn", "[" + CorpIosRule + "," + DefaultRule + "]"), posted[0]);
        AssertBody(LinkBody("autumn", "[" + DefaultRule + "]"), posted[1]);
        Assert.Contains("✓ Link created: go.example.com/autumn", workspace.Cli.StdoutLines);
    }

    [Fact]
    public async Task A_refused_store_url_leaves_out_only_the_rule_it_names()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.AndroidAppObject());
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ =>
        {
            posts++;
            return posts == 1
                ? CliHarness.ProblemResponse(
                    HttpStatusCode.UnprocessableEntity,
                    "unsafe-target",
                    errors: new Dictionary<string, string[]> { ["routing_rules[1].then.store_url"] = ["The host has a bad reputation"] })
                : workspace.CreateLink();
        });
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [CreateLinkQuestion, TargetQuestion, SlugQuestion, OpenAppQuestion, AndroidSdkKeyQuestion, IosSdkKeyQuestion],
            workspace.Questions);
        Assert.Equal(
            [
                "! The server refused the store URL of the Android app com.example.shop: The host has a bad reputation. Android visitors"
                    + " go to the target URL for now.",
            ],
            workspace.Cli.StderrLines);
        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath);
        Assert.Equal(2, posted.Count);
        AssertBody(LinkBody("autumn", "[" + IosRule + "," + AndroidRule + "," + DefaultRule + "]"), posted[0]);
        AssertBody(LinkBody("autumn", "[" + IosRule + "," + DefaultRule + "]"), posted[1]);
    }

    [Fact]
    public async Task A_refused_rule_that_setup_did_not_build_stops_instead_of_asking_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ => CliHarness.ProblemResponse(
            HttpStatusCode.UnprocessableEntity,
            "unsafe-target",
            errors: new Dictionary<string, string[]> { ["routing_rules[0].then.url"] = ["The host resolves to a private network address."] }));
        workspace.Answer(Target, "autumn");
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([AddAppQuestion, CreateLinkQuestion, TargetQuestion, SlugQuestion], workspace.Questions);
        Assert.Equal("✗ The server's URL safety policy refused the target URL.", workspace.Cli.StderrLines[0]);
        Assert.Contains(workspace.Cli.StderrLines, line => line.Contains("routing_rules[0].then.url", StringComparison.Ordinal));
        AssertBody(LinkBody("autumn", "[]"), Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)));
    }

    [Fact]
    public async Task A_link_that_should_not_open_the_apps_gets_no_rules_of_its_own()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        workspace.Answer(Target, "autumn");
        workspace.Confirm(true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CreateLinkQuestion, TargetQuestion, SlugQuestion, OpenAppQuestion, IosSdkKeyQuestion], workspace.Questions);
        AssertBody(LinkBody("autumn", "[]"), Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)));
    }

    [Fact]
    public async Task A_link_on_a_switched_off_domain_warns_that_it_answers_404()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.SwitchedOffDomainObject());
        workspace.Answer(Target, "autumn");
        workspace.Confirm(false, false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! go.example.com is switched off, so the link answers 404 until the domain is switched on: `kyberware domains edit"
                    + " go.example.com --activate`.",
            ],
            workspace.Cli.StderrLines);
        Assert.Contains("✓ Link created: go.example.com/autumn", workspace.Cli.StdoutLines);
    }

    [Fact]
    public async Task With_several_domains_the_hint_names_the_link_by_its_short_link()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Domains.Add(WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        workspace.Answer(Target, "autumn");
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                .. Intro,
                DomainDone + ", and 1 more",
                DnsDone,
                AddAppLater,
                "✓ Link created: go.example.com/autumn",
                "· Try it: `kyberware links test go.example.com/autumn`",
            ],
            workspace.Cli.StdoutLines[..8]);
    }

    [Fact]
    public async Task A_refused_link_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync();
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.LinksPath);
        workspace.Answer(Target, "autumn");
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This API key may not create links: that needs an editor, admin or owner key with the links:write scope.",
                WhoamiHint,
            ],
            workspace.Cli.StderrLines);
        Assert.Single(workspace.Writes());
    }

    /// <summary>The body of the link on the fixture domain to <see cref="Target"/> with a slug and rules.</summary>
    private static string LinkBody(string slug, string rules) =>
        $$"""
        {"domain_id":"0193a7c2-0000-7000-8000-00000000d001","slug":"{{slug}}","target_url":"https://shop.example.com/autumn",
         "routing_rules":{{rules}},"utm":{},"tags":[],"is_active":true}
        """;

    /// <summary>A workspace with one domain (by default the fixture domain, active and checked), no app and no link.</summary>
    private static async Task<SetupWorkspace> StartWithDomainAsync(JsonObject? domain = null)
    {
        SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(domain ?? WorkspaceFixtures.DomainObject());
        return workspace;
    }
}
