using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary><c>kyberware setup</c> from an empty workspace to the checklist at the end, question by question.</summary>
public sealed class SetupFlowTests
{
    private const string NotVisibleYet =
        "! The record is not visible yet. DNS changes can take minutes, sometimes hours, and a check made before the record"
        + " existed can be remembered for up to an hour.";

    private const string VerifyLater =
        "· Skipped. Run `kyberware domains verify go.example.com` once the record is visible; until then the domain answers no links.";

    private const string Verified = "✓ DNS ownership of go.example.com verified. The domain is switched on.";

    private const string AppTodo = "  · App          none yet · needed to open links in your app";

    [Fact]
    public async Task An_empty_workspace_on_a_server_that_wants_the_dns_record_is_set_up_step_by_step()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.NewDomain = (host, id) => WorkspaceFixtures.PendingDomainObject(host, id);
        workspace.Answer("go.example.com", "ios", WorkspaceFixtures.Bundle, "abcde12345", "id123456789", Target, "autumn");
        workspace.Confirm(true, false, true, false, true, true, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                DomainQuestion,
                CheckRecordQuestion,
                KeepCheckingQuestion,
                AddAppQuestion,
                PlatformQuestion,
                BundleIdQuestion,
                TeamIdQuestion,
                AppStoreIdQuestion,
                AnotherAppQuestion,
                CreateLinkQuestion,
                TargetQuestion,
                SlugQuestion,
                OpenAppQuestion,
                IosSdkKeyQuestion,
            ],
            workspace.Questions);
        Assert.Equal([(AppStoreIdQuestion, string.Empty), (SlugQuestion, string.Empty)], workspace.Cli.Prompt.OptionalQuestions);
        Assert.Equal(
            [
                .. Intro,
                DomainAdded,
                .. RecordLines,
                VerifyLater,
                "✓ App registered: iOS · com.example.shop, paired with go.example.com.",
                "✓ Link created: go.example.com/autumn",
                "· Try it: `kyberware links test autumn`",
                string.Empty,
                "Setup  3 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  ! DNS check    waiting for the TXT record",
                Detail("name", WorkspaceFixtures.TxtHost, 7),
                Detail("type", "TXT", 7),
                Detail("value", WorkspaceFixtures.TxtValue, 7),
                Detail("then", "kyberware domains verify go.example.com", 7),
                "  ✓ App          iOS · com.example.shop",
                "  ✓ First link   go.example.com/autumn",
                "  · SDK key      optional · needed by the Kyberware SDK in your app",
                Detail("next", "kyberware apps sdk-keys create com.example.shop", 7),
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Equal(
            [
                NotVisibleYet,
                "! go.example.com is waiting for its DNS TXT record, so the link answers 404 until `kyberware domains verify"
                    + " go.example.com` succeeds.",
            ],
            workspace.Cli.StderrLines);

        Assert.Equal(
            [
                "GET /api/v1/tenants/me",
                "GET /api/v1/domains?limit=200",
                "GET /api/v1/apps?limit=200",
                "GET /api/v1/links?include_quarantined=true&limit=2",
                "GET /api/v1/domains?limit=200",
                "POST /api/v1/domains",
                "POST " + WorkspaceFixtures.VerifyOwnershipPath(),
                "POST /api/v1/apps",
                "POST /api/v1/links",
                "GET /api/v1/tenants/me",
                "GET /api/v1/domains?limit=200",
                "GET /api/v1/apps?limit=200",
                "GET /api/v1/links?include_quarantined=true&limit=2",
                "GET " + WorkspaceFixtures.SdkKeysPath() + "?limit=200",
            ],
            workspace.RequestLines());
        List<CapturedRequest> writes = workspace.Writes();
        AssertBody("""{"host":"go.example.com","is_default":true}""", writes[0]);
        Assert.Null(writes[1].Body);
        AssertBody(
            """
            {"platform":"ios","bundle_id":"com.example.shop","team_id":"ABCDE12345","cert_fingerprints":[],"store_id":"123456789",
             "domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}
            """,
            writes[2]);
        AssertBody(
            """
            {"domain_id":"0193a7c2-0000-7000-8000-00000000d001","slug":"autumn","target_url":"https://shop.example.com/autumn",
             "routing_rules":[
               {"id":"app-ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","store_url":"https://apps.apple.com/app/id123456789","interstitial":"auto"}},
               {"id":"default","then":{"action":"web","url":"https://shop.example.com/autumn","interstitial":"auto"}}],
             "utm":{},"tags":[],"is_active":true}
            """,
            writes[3]);
        Assert.Empty(workspace.Cli.Delays);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_found_record_switches_the_domain_on_and_later_steps_use_the_domain_read_again()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.NewDomain = (host, id) => WorkspaceFixtures.PendingDomainObject(host, id);
        workspace.RecordFound = _ => true;
        workspace.Answer("go.example.com", Target, string.Empty);
        workspace.Confirm(true, false, false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [DomainQuestion, CheckRecordQuestion, CheckHttpsQuestion, AddAppQuestion, CreateLinkQuestion, TargetQuestion, SlugQuestion],
            workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                DomainAdded,
                .. RecordLines,
                Verified,
                PointAtEdge,
                CheckLater,
                AddAppLater,
                "✓ Link created: go.example.com/Gen4Slug",
                "· Try it: `kyberware links test Gen4Slug`",
                string.Empty,
                "Setup  2 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  · DNS check    go.example.com not checked yet",
                Detail("next", "kyberware domains verify go.example.com", 6),
                AppTodo,
                Detail("next", "kyberware apps add ios <bundle-id> --team-id <team-id>", 6),
                Detail("or", "kyberware apps add android <package-name> --fingerprint <sha256>", 6),
                "  ✓ First link   go.example.com/Gen4Slug",
                "  · SDK key      optional · after the app",
                StatusLine,
            ],
            workspace.Cli.StdoutLines);

        // The domain was read again after the match, so no warning says the link answers 404.
        Assert.Empty(workspace.Cli.StderrLines);
        Assert.Contains("GET " + WorkspaceFixtures.DomainPath(), workspace.RequestLines());
        Assert.Equal(1, workspace.OwnershipChecks);
        AssertBody(
            """
            {"domain_id":"0193a7c2-0000-7000-8000-00000000d001","target_url":"https://shop.example.com/autumn","routing_rules":[],
             "utm":{},"tags":[],"is_active":true}
            """,
            workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.LinksPath)[0]);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task On_a_server_without_the_dns_record_the_new_domain_gets_its_https_check()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Answer("go.example.com");
        workspace.Confirm(true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([DomainQuestion, CheckHttpsQuestion, AddAppQuestion, CreateLinkQuestion], workspace.Questions);

        // No app is paired with the new domain, so the checks come without their last line, the propagation notice.
        Assert.Equal(
            [
                .. Intro,
                DomainAdded,
                PointAtEdge,
                .. AllOkChecks[..^1],
                Passed,
                AddAppLater,
                CreateLinkLater,
                string.Empty,
                "Setup  2 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  ✓ DNS check    https://go.example.com answers · checked 2026-12-01 11:59",
                AppTodo,
                Detail("next", "kyberware apps add ios <bundle-id> --team-id <team-id>", 6),
                Detail("or", "kyberware apps add android <package-name> --fingerprint <sha256>", 6),
                "  · First link   none yet",
                Detail("next", "kyberware links create <url>", 6),
                "  · SDK key      optional · after the app",
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Empty(workspace.Cli.StderrLines);
        Assert.Equal(0, workspace.OwnershipChecks);
        List<CapturedRequest> writes = workspace.Writes();
        Assert.Equal(2, writes.Count);
        Assert.Equal(WorkspaceFixtures.VerifyPath(), writes[1].Uri.AbsolutePath);
        Assert.Null(writes[1].Body);
        workspace.AssertKeys();
    }
}
