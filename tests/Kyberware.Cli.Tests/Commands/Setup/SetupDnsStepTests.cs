using System.Net;
using System.Text.Json.Nodes;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>Step 2 of <c>kyberware setup</c>: the DNS ownership record, the wait for it and the HTTPS and association check.</summary>
public sealed class SetupDnsStepTests
{
    private const string NotVisibleYet =
        "! The record is not visible yet. DNS changes can take minutes, sometimes hours, and a check made before the record"
        + " existed can be remembered for up to an hour.";

    private const string StillNotVisible = "! The record was still not visible after 10 minutes.";

    private const string VerifyLater =
        "· Skipped. Run `kyberware domains verify go.example.com` once the record is visible; until then the domain answers no links.";

    private const string Verified = "✓ DNS ownership of go.example.com verified. The domain is switched on.";

    private const string WaitLine =
        "· Checking for the TXT record of go.example.com every 30 seconds for up to 10 minutes. Press Ctrl+C to stop.";

    private const string ChangeDomainsMessage =
        "✗ This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.";

    [Fact]
    public async Task Declining_the_check_points_to_domains_verify_without_a_request()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.PendingDomainObject());
        workspace.Confirm(false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CheckRecordQuestion], workspace.Questions);
        Assert.Equal(
            [.. Intro, DomainDone, .. RecordLines, VerifyLater, AppDone, LinkDone, SdkKeyDone, string.Empty, "Setup  4 of 5 done"],
            workspace.Cli.StdoutLines[..18]);
        Assert.Empty(workspace.Cli.StderrLines);
        Assert.Empty(workspace.Writes());
    }

    [Fact]
    public async Task A_wait_that_runs_out_checks_21_times_every_30_seconds_then_moves_on()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.PendingDomainObject());
        workspace.Confirm(true, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CheckRecordQuestion, KeepCheckingQuestion], workspace.Questions);
        Assert.Equal(22, workspace.OwnershipChecks);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(30), 20), workspace.Cli.Delays);
        Assert.Equal(
            [.. Intro, DomainDone, .. RecordLines, WaitLine, VerifyLater, AppDone],
            workspace.Cli.StdoutLines[..15]);
        Assert.Equal([NotVisibleYet, StillNotVisible], workspace.Cli.StderrLines);
        Assert.Empty(workspace.Cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainPath()));
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_record_found_during_the_wait_switches_the_domain_on_and_offers_the_https_check()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.PendingDomainObject());
        workspace.RecordFound = check => check == 3;
        workspace.Confirm(true, true, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CheckRecordQuestion, KeepCheckingQuestion, CheckHttpsQuestion], workspace.Questions);
        Assert.Equal(3, workspace.OwnershipChecks);
        Assert.Equal([TimeSpan.FromSeconds(30)], workspace.Cli.Delays);
        Assert.Equal(
            [.. Intro, DomainDone, .. RecordLines, WaitLine, Verified, PointAtEdge, CheckLater, AppDone, LinkDone, SdkKeyDone],
            workspace.Cli.StdoutLines[..19]);
        Assert.Equal([NotVisibleYet], workspace.Cli.StderrLines);
        Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainPath()));
        Assert.Contains("  · DNS check    go.example.com not checked yet", workspace.Cli.StdoutLines);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task An_active_domain_without_verified_ownership_shows_the_record_and_gets_its_https_check()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.PendingDomainObject(isActive: true));
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CheckRecordQuestion, CheckHttpsQuestion], workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                .. RecordLines[..^1],
                "· Until it is verified, another workspace can take go.example.com with a DNS record of its own, also while the domain is on.",
                "· Skipped. Run `kyberware domains verify go.example.com` once the record is visible.",
                PointAtEdge,
                .. AllOkChecks,
                Passed,
                AppDone,
                LinkDone,
                SdkKeyDone,
            ],
            workspace.Cli.StdoutLines[..25]);
        Assert.Empty(workspace.Cli.StderrLines);
        Assert.Equal(0, workspace.OwnershipChecks);
        Assert.Single(workspace.Writes());
    }

    [Fact]
    public async Task A_failed_check_is_a_warning_and_setup_goes_on()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.DomainObject(tls: "failed"));
        workspace.Association = (host, id) => WorkspaceFixtures.FailedVerification(host, id);
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CheckHttpsQuestion], workspace.Questions);
        Assert.Equal(
            [
                "! go.example.com failed 1 of 4 checks. Fix what the checks name, then run `kyberware domains verify go.example.com`.",
            ],
            workspace.Cli.StderrLines);
        string[] lines = workspace.Cli.StdoutLines;
        Assert.Equal([.. Intro, DomainDone, PointAtEdge, string.Empty, "Checks of go.example.com  2026-12-01 11:59"], lines[..7]);
        Assert.Contains(CheckItem("✗", "Apple file", "The association file answered with HTTP status 404."), lines);
        Assert.Contains(
            Detail(
                "next",
                "Make /.well-known/apple-app-site-association on go.example.com answer with status 200; the Kyberware edge serves it"
                    + " when the host points at it.",
                6,
                15),
            lines);
        Assert.Contains(AppDone, lines);
        Assert.DoesNotContain(Passed, lines);
    }

    [Fact]
    public async Task A_refused_ownership_check_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.PendingDomainObject());
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath());
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], workspace.Cli.StderrLines);
        Assert.Single(workspace.Writes());
    }

    [Fact]
    public async Task A_refused_association_check_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.UncheckedDomainObject());
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.VerifyPath());
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], workspace.Cli.StderrLines);
        Assert.Single(workspace.Writes());
    }

    [Fact]
    public async Task A_failed_server_check_stops_setup_with_the_translated_error()
    {
        using SetupWorkspace workspace = await StartWithDomainAsync(WorkspaceFixtures.UncheckedDomainObject());
        workspace.Cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.VerifyPath(),
            _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The Kyberware server failed while handling the request.", workspace.Cli.StderrLines[0]);
        Assert.DoesNotContain(AppDone, workspace.Cli.StdoutLines);
    }

    /// <summary>A workspace that is set up but for its domain, which is <paramref name="domain"/>.</summary>
    private static async Task<SetupWorkspace> StartWithDomainAsync(JsonObject domain)
    {
        SetupWorkspace workspace = await StartDoneAsync();
        workspace.Domains[0] = domain;
        return workspace;
    }
}
