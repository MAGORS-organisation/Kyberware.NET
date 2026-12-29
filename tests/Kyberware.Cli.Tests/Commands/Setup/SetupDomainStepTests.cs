using System.Net;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>Step 1 of <c>kyberware setup</c>: adding the first domain, choosing the default, switching a domain on.</summary>
public sealed class SetupDomainStepTests
{
    private const string ChooseQuestion = "Which one should new links use? (go.example.com, links.example.org):";

    private const string SwitchOnQuestion = "go.example.com is switched off, so its links answer 404. Switch it on?";

    [Fact]
    public async Task A_text_that_is_not_a_host_and_a_taken_domain_are_asked_again()
    {
        using SetupWorkspace workspace = await StartAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.DomainsPath, _ =>
        {
            posts++;
            return posts == 1
                ? CliHarness.ProblemResponse(HttpStatusCode.Conflict, "domain-taken")
                : workspace.CreateDomain();
        });
        workspace.Answer("not a host", "taken.example.com", "go.example.com");
        workspace.Confirm(false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([DomainQuestion, DomainQuestion, DomainQuestion, CheckHttpsQuestion, AddAppQuestion, CreateLinkQuestion], workspace.Questions);
        Assert.Equal(
            [
                "! \"not a host\" is not a domain name. Use a host such as go.example.com.",
                "✗ That domain is already registered on this Kyberware server.",
                "  Use a different host name. If the domain is yours, ask the server operator.",
            ],
            workspace.Cli.StderrLines);
        Assert.Equal([.. Intro, DomainAdded, PointAtEdge, CheckLater, AddAppLater, CreateLinkLater], workspace.Cli.StdoutLines[..8]);

        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.DomainsPath);
        Assert.Equal(2, posted.Count);
        AssertBody("""{"host":"taken.example.com","is_default":true}""", posted[0]);
        AssertBody("""{"host":"go.example.com","is_default":true}""", posted[1]);

        // The list is read at the start, once more before the first domain is added (not again for the second
        // try) and at the end.
        Assert.Equal(3, workspace.Cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainsPath).Count);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_taken_host_shows_its_record_and_asks_again()
    {
        using SetupWorkspace workspace = await StartAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.DomainsPath, _ =>
        {
            posts++;
            return posts == 1 ? WorkspaceFixtures.TakenHostResponse() : workspace.CreateDomain();
        });
        workspace.Answer("Go.Example.com", "go.example.com");
        workspace.Confirm(false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([DomainQuestion, DomainQuestion], workspace.Questions.Take(2));
        Assert.Equal([.. Intro, .. RecordBlock, DomainAdded], workspace.Cli.StdoutLines[..9]);
        Assert.Equal(
            [
                "✗ That domain is already registered on this Kyberware server.",
                "  If you own go.example.com, publish the DNS record above at your DNS provider, then enter the host again, or run"
                    + " `kyberware setup` later. DNS changes can take minutes, sometimes hours, and a check made before the record existed"
                    + " can be remembered for up to an hour. If you do not own it, use a different host name.",
            ],
            workspace.Cli.StderrLines);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_key_typed_as_the_host_is_never_echoed()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Answer(CliHarness.ApiKey, "go.example.com");
        workspace.Confirm(false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([DomainQuestion, DomainQuestion], workspace.Questions.Take(2));
        string warning = Assert.Single(workspace.Cli.StderrLines);
        Assert.StartsWith("! \"", warning, StringComparison.Ordinal);
        Assert.EndsWith("\" is not a domain name. Use a host such as go.example.com.", warning, StringComparison.Ordinal);
        workspace.Cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Several_domains_without_a_default_ask_which_one_new_links_use_until_one_is_named()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.DomainObject(isDefault: false));
        workspace.Domains.Add(WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId]));
        workspace.Links.Add(LinkFixtures.LinkObject());
        workspace.SdkKeys[WorkspaceFixtures.IosAppId] = [WorkspaceFixtures.SdkKeyObject()];
        workspace.Answer("nope.example.com", "https://LINKS.example.org/");

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([ChooseQuestion, ChooseQuestion], workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                "✓ links.example.org is now the default domain.",
                "✓ DNS check: https://links.example.org answers · checked 2026-11-30 09:00",
                AppDone,
                LinkDone,
                SdkKeyDone,
                string.Empty,
                "Setup  5 of 5 done",
                "  ✓ Domain       links.example.org, default, and 1 more",
                "  ✓ DNS check    https://links.example.org answers · checked 2026-11-30 09:00",
                "  ✓ App          iOS · com.example.shop",
                "  ✓ First link   go.example.com/autumn",
                "  ✓ SDK key      SdKy1234 for iOS · com.example.shop",
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Equal(
            [
                "! Several domains and none is the default for new links.",
                "! nope.example.com is not a domain of this workspace.",
            ],
            workspace.Cli.StderrLines);
        CapturedRequest patch = Assert.Single(workspace.Writes());
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId), patch.Uri.AbsolutePath);
        AssertBody("""{"is_default":true}""", patch);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_switched_off_domain_is_switched_on_and_yes_does_not_skip_the_question()
    {
        using SetupWorkspace workspace = await StartDoneAsync();
        workspace.Domains[0] = WorkspaceFixtures.SwitchedOffDomainObject();
        workspace.Confirm(true);

        int exit = await workspace.RunAsync("--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([SwitchOnQuestion], workspace.Questions);
        Assert.Equal(
            [.. Intro, "✓ go.example.com is switched on.", DnsDone, AppDone, LinkDone, SdkKeyDone],
            workspace.Cli.StdoutLines[..8]);
        Assert.Empty(workspace.Cli.StderrLines);
        CapturedRequest patch = Assert.Single(workspace.Writes());
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(WorkspaceFixtures.DomainPath(), patch.Uri.AbsolutePath);
        AssertBody("""{"is_active":true}""", patch);
        Assert.Contains("Setup  5 of 5 done", workspace.Cli.StdoutLines);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_switched_off_domain_left_off_gets_no_https_or_association_check()
    {
        using SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.SwitchedOffDomainObject());
        workspace.Answer("android", WorkspaceFixtures.Bundle, WorkspaceFixtures.FingerprintHex);
        workspace.Confirm(false, true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                SwitchOnQuestion,
                AddAppQuestion,
                PlatformQuestion,
                PackageNameQuestion,
                FingerprintQuestion,
                AnotherAppQuestion,
                CreateLinkQuestion,
                AndroidSdkKeyQuestion,
            ],
            workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                "· Skipped. Switch it on later: `kyberware domains edit go.example.com --activate`",
                "✓ App registered: Android · com.example.shop, paired with go.example.com.",
                "· The fingerprint must belong to the app signing key from Play Console (Protected with Play, Play app signing), not to"
                    + " your upload key.",
                CreateLinkLater,
                string.Empty,
                "Setup  1 of 5 done",
                "  ! Domain       go.example.com is switched off",
                Detail("next", "kyberware domains edit go.example.com --activate", 6),
                "  · DNS check    after go.example.com is switched on",
                "  ✓ App          Android · com.example.shop",
                "  · First link   none yet",
                Detail("next", "kyberware links create <url>", 6),
                "  · SDK key      optional · needed by the Kyberware SDK in your app",
                Detail("next", "kyberware apps sdk-keys create com.example.shop", 6),
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Empty(workspace.Cli.StderrLines);
        Assert.Empty(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyPath()));
        CapturedRequest app = Assert.Single(workspace.Writes());
        AssertBody(
            $$"""
            {"platform":"android","bundle_id":"com.example.shop","cert_fingerprints":["{{WorkspaceFixtures.Fingerprint}}"],
             "domain_ids":["{{WorkspaceFixtures.DomainId}}"]}
            """,
            app);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_refused_switch_on_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartDoneAsync();
        workspace.Domains[0] = WorkspaceFixtures.SwitchedOffDomainObject();
        workspace.Forbid(HttpMethod.Patch, WorkspaceFixtures.DomainPath());
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This API key may not change or check domains: that needs an admin or owner key with the domains:read and"
                    + " domains:write scopes.",
                WhoamiHint,
            ],
            workspace.Cli.StderrLines);
        Assert.Single(workspace.Writes());
    }
}
