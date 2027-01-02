using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainVerifyTests
{
    private const string Verified = "✓ DNS ownership of go.example.com verified. The domain is switched on.";

    private const string Passed = "✓ go.example.com passed every check.";

    private const string WaitLine =
        "· Checking for the TXT record of go.example.com every 30 seconds for up to 10 minutes. Press Ctrl+C to stop.";

    private const string FailedHint =
        "  Fix what the checks above name, then run `kyberware domains verify go.example.com` again. "
        + "`kyberware domains history go.example.com` shows since when.";

    private const string Resolves = "The host resolves to a public address.";

    private const string Answers = "The host answered over HTTPS with a certificate this engine trusts.";

    private const string Present = "The association file is present, well formed and lists the expected identifiers.";

    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_domain_that_needs_no_record_runs_only_the_association_checks()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath()));
        CapturedRequest verify = Assert.Single(Writes(cli));
        Assert.Equal(WorkspaceFixtures.VerifyPath(), verify.Uri.AbsolutePath);
        Assert.Null(verify.Body);
        AssertKey(verify);
        Assert.Equal([.. AllOkChecklist(), Passed], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_found_record_switches_the_domain_on_and_the_checks_follow()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        AnswerOwnership(cli, verified: true);
        AnswerVerifiedDomain(cli);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "GET " + WorkspaceFixtures.DomainsPath,
                "POST " + WorkspaceFixtures.VerifyOwnershipPath(),
                "GET " + WorkspaceFixtures.DomainPath(),
                "POST " + WorkspaceFixtures.VerifyPath(),
                "GET " + WorkspaceFixtures.AppsPath,
            ],
            cli.Requests.Select(request => request.Method.Method + " " + request.Uri.AbsolutePath).ToArray());
        List<CapturedRequest> posts = Writes(cli);
        Assert.All(posts, post => Assert.Null(post.Body));
        Assert.NotEqual(AssertKey(posts[0]), AssertKey(posts[1]));
        Assert.Equal([Verified, .. AllOkChecklist(), Passed], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_missing_record_on_a_domain_waiting_for_dns_exits_5_without_the_association_checks()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        AnswerOwnership(cli, verified: false);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyPath()));
        Assert.Equal(RecordBlock, cli.StdoutLines);
        string[] errors = cli.StderrLines;
        Assert.Equal("✗ The TXT record for go.example.com was not found.", errors[0]);
        Assert.Equal(NotFoundHint("go.example.com"), Flat(string.Join(' ', errors[1..])));
    }

    [Theory]
    [InlineData("go.shop.co.uk")]
    [InlineData("shop.co.uk")]
    [InlineData("links.example.com.au")]
    public async Task The_hint_for_a_missing_record_gives_a_fixed_example_whatever_the_public_suffix_of_the_host(string host)
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject(host));
        AnswerOwnership(cli, verified: false);

        int exit = await cli.RunAsync("domains", "verify", host);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string[] errors = cli.StderrLines;
        Assert.Equal("✗ The TXT record for " + host + " was not found.", errors[0]);
        string hint = Flat(string.Join(' ', errors[1..]));
        Assert.Equal(NotFoundHint(host), hint);
        Assert.DoesNotContain("_kyberware-verify.go.shop", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("_kyberware-verify.shop", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("_kyberware-verify.links", hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_record_on_an_active_domain_only_warns_and_the_checks_decide()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject(isActive: true));
        AnswerOwnership(cli, verified: false);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                .. RecordBlock,
                "· Publish the record above, then run `kyberware domains verify go.example.com` again.",
                "· Until it is verified, another workspace can take go.example.com with a DNS record of its own, also while the domain is on.",
                .. AllOkChecklist(),
                Passed,
            ],
            cli.StdoutLines);
        Assert.Equal(
            [
                "! The TXT record for go.example.com was not found. go.example.com keeps serving links, but once switched off it "
                    + "cannot be switched on again until the record is verified.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_record_not_in_the_kyberware_form_exits_1_before_any_check()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.UntrustedDomainObject());
        AnswerOwnership(cli, verified: true);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(Writes(cli));
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            [
                "✗ The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.",
                "  Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Wait_keeps_checking_every_30_seconds_until_the_record_is_found()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        cli.AnswerSequence(
            HttpMethod.Post,
            WorkspaceFixtures.VerifyOwnershipPath(),
            () => Ownership(verified: false),
            () => Ownership(verified: false),
            () => Ownership(verified: true));
        AnswerVerifiedDomain(cli);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--wait");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> checks = cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath());
        Assert.Equal(3, checks.Count);
        Assert.Equal(3, checks.Select(AssertKey).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal([Poll, Poll], cli.Delays);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.DomainPath()));
        Assert.Equal([WaitLine, Verified, .. AllOkChecklist(), Passed], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_wait_that_runs_out_exits_5_without_the_association_checks()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        AnswerOwnership(cli, verified: false);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--wait", "--timeout", "1M");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath()).Count);
        Assert.Equal([Poll, Poll], cli.Delays);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyPath()));
        Assert.Equal(
            [
                "· Checking for the TXT record of go.example.com every 30 seconds for up to 1 minute. Press Ctrl+C to stop.",
                .. RecordBlock,
            ],
            cli.StdoutLines);
        Assert.Equal(
            [
                "✗ The TXT record for go.example.com was still not found after 1 minute.",
                "  Check the record at your DNS provider: the name (a provider that adds the domain by itself needs only the part "
                    + "before your zone), the type TXT and the whole value. Then run `kyberware domains verify go.example.com` again.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Ctrl_C_during_the_wait_stops_the_check_with_exit_code_130()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        using CancellationTokenSource stop = new();
        cli.Cancellation = stop;
        int posts = 0;
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath(), _ =>
        {
            posts++;
            if (posts == 2)
            {
                stop.Cancel();
            }

            return Ownership(verified: false);
        });
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--wait");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(2, posts);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyPath()));
        Assert.Equal(
            ["✗ The check was stopped.", "  Run `kyberware domains verify go.example.com --wait` again."],
            cli.StderrLines);
    }

    [Theory]
    [InlineData("✗ --timeout needs --wait.", "--timeout 30m")]
    [InlineData("✗ --timeout needs a duration such as 90d, 12h or 30m.", "--wait --timeout 2x")]
    [InlineData("✗ --timeout must be between 1 minute and 24 hours.", "--wait --timeout 30s")]
    [InlineData("✗ --timeout must be between 1 minute and 24 hours.", "--wait --timeout 25h")]
    public async Task A_wrong_timeout_stops_before_any_request(string message, string options)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["domains", "verify", "go.example.com", .. options.Split(' ')]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal([message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData(false, "· go.example.com needs no TXT record on this server, so there is nothing to wait for.")]
    [InlineData(true, "· The DNS ownership of go.example.com is already verified, so there is nothing to wait for.")]
    public async Task Wait_without_a_pending_record_has_nothing_to_wait_for(bool verified, string line)
    {
        using CliHarness cli = await SignedInAsync(
            false,
            verified ? WorkspaceFixtures.VerifiedDomainObject() : WorkspaceFixtures.DomainObject());
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--wait");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath()));
        Assert.Empty(cli.Delays);
        Assert.Equal([line, .. AllOkChecklist(), Passed], cli.StdoutLines);
    }

    [Fact]
    public async Task A_switched_off_domain_is_warned_about_and_its_failed_check_names_the_switch()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.SwitchedOffDomainObject());
        AnswerAssociation(cli, WorkspaceFixtures.FailedVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                string.Empty,
                "Checks of go.example.com  2026-12-01 11:59",
                Item("✓", "DNS", Resolves),
                Item("✓", "HTTPS", Answers),
                Item("✗", "Apple file", "The association file answered with HTTP status 404."),
                Next(
                    "The edge serves /.well-known/apple-app-site-association only for active domains. Switch go.example.com on with "
                        + "kyberware domains edit go.example.com --activate."),
                Item("✓", "Android file", Present),
                "· " + WorkspaceFixtures.PropagationNotice,
            ],
            cli.StdoutLines);
        Assert.Equal(
            [
                "! go.example.com is switched off, so the edge serves no app association files and the Apple and Android checks fail "
                    + "while apps are paired with it. Switch it on with `kyberware domains edit go.example.com --activate`.",
                "✗ go.example.com failed 1 of 4 checks.",
                FailedHint,
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_warning_is_tolerated_and_its_hint_names_the_android_app()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.VerifyPath(), HttpStatusCode.OK, WorkspaceFixtures.WarningVerification().ToJsonString());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(Item("!", "Android file", "The fingerprint looks like an upload certificate."), lines[5]);
        Assert.Equal(
            Next(
                "Declare the Play App Signing fingerprint: kyberware apps edit android:com.example.shop "
                    + "--play-signing-fingerprints <sha256>."),
            lines[6]);
        Assert.Equal("✓ go.example.com passed every check, with 1 warning.", lines[^1]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Two_warnings_are_counted_in_the_plural()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        JsonObject answer = WorkspaceFixtures.VerificationObject(
            [
                WorkspaceFixtures.CheckObject("dns", "ok", Resolves),
                WorkspaceFixtures.CheckObject("aasa", "warning", "Odd."),
                WorkspaceFixtures.CheckObject("assetlinks", "warning", "Odder."),
            ]);
        AnswerAssociation(cli, answer);

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("✓ go.example.com passed every check, with 2 warnings.", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_domain_no_app_is_paired_with_gets_no_propagation_notice()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.VerifyPath(),
            HttpStatusCode.OK,
            WorkspaceFixtures.AllOkVerification().ToJsonString());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId]));

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([.. AllOkChecklist()[..^1], Passed], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Apps_the_key_may_not_read_keep_the_propagation_notice()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.VerifyPath(),
            HttpStatusCode.OK,
            WorkspaceFixtures.AllOkVerification().ToJsonString());
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([.. AllOkChecklist(), Passed], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_failed_check_exits_5_after_the_document()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerAssociation(cli, WorkspaceFixtures.FailedVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.DomainId, result["domain_id"]!.GetValue<string>());
        Assert.Equal("go.example.com", result["host"]!.GetValue<string>());
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Null(result["ownership"]);
        Assert.Equal("failed", result["association"]!["checks"]![2]!["status"]!.GetValue<string>());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.AppsPath));
        Assert.Equal(["✗ go.example.com failed 1 of 4 checks.", FailedHint], cli.StderrLines);
    }

    [Fact]
    public async Task Json_carries_both_steps_when_both_ran()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        AnswerOwnership(cli, verified: true);
        AnswerVerifiedDomain(cli);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal("ownership", result["ownership"]!["checks"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(4, result["association"]!["checks"]!.AsArray().Count);
        Assert.Equal([Verified, Passed], cli.StderrLines);
    }

    [Fact]
    public async Task A_missing_record_still_prints_the_document_for_scripts()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        AnswerOwnership(cli, verified: false);

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.False(result["ownership"]!["ok"]!.GetValue<bool>());
        Assert.Null(result["association"]);
    }

    [Fact]
    public async Task Csv_has_one_row_per_check_the_ownership_check_first()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject(isActive: true));
        AnswerOwnership(cli, verified: false);
        AnswerAssociation(cli, WorkspaceFixtures.AllOkVerification());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "check,status,codes,detail",
                "ownership,failed,dns.txt_mismatch,Expected TXT record at " + WorkspaceFixtures.TxtHost + " with value '"
                    + WorkspaceFixtures.TxtValue + "'.",
                "dns,ok,," + Resolves,
                "tls,ok,," + Answers,
                "aasa,ok,,\"" + Present + "\"",
                "assetlinks,ok,,\"" + Present + "\"",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_that_may_not_check_ownership_gets_the_change_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        Forbid(cli, HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ChangeDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered POST " + WorkspaceFixtures.VerifyOwnershipPath()
                + " with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_run_the_checks_gets_the_change_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Post, WorkspaceFixtures.VerifyPath());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "verify", "go.example.com");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], cli.StderrLines);
        Assert.Empty(Writes(cli));
    }

    /// <summary>The checklist of <see cref="WorkspaceFixtures.AllOkVerification"/> with the propagation notice, its last line.</summary>
    private static string[] AllOkChecklist() =>
    [
        string.Empty,
        "Checks of go.example.com  2026-12-01 11:59",
        Item("✓", "DNS", Resolves),
        Item("✓", "HTTPS", Answers),
        Item("✓", "Apple file", Present),
        Item("✓", "Android file", Present),
        "· " + WorkspaceFixtures.PropagationNotice,
    ];

    /// <summary>The hint after a missing record without <c>--wait</c>, flattened to one line.</summary>
    private static string NotFoundHint(string host) =>
        "Publish the record above at your DNS provider; if it adds the domain by itself, enter only the part before your zone, "
            + "for example _kyberware-verify.go for go.example.com. DNS changes can take minutes, sometimes hours; run "
            + "`kyberware domains verify " + host + "` again, or add --wait to keep checking.";

    /// <summary>One checklist item line: two spaces, the mark, a space, the label padded to 15 and the text.</summary>
    private static string Item(string mark, string label, string text) => "  " + mark + " " + label.PadRight(15) + text;

    /// <summary>One <c>next</c> detail line under a checklist item.</summary>
    private static string Next(string hint) => new string(' ', 19) + "next  " + hint;

    /// <summary>Answers <c>GET /api/v1/domains/{id}</c>, the read after a match, with the verified domain.</summary>
    private static void AnswerVerifiedDomain(CliHarness cli) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.DomainPath(), HttpStatusCode.OK, WorkspaceFixtures.VerifiedDomainObject().ToJsonString());

    /// <summary>An answer of the ownership check.</summary>
    private static HttpResponseMessage Ownership(bool verified) =>
        CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceFixtures.OwnershipVerification(verified).ToJsonString());

    /// <summary>Answers the ownership check, always the same.</summary>
    private static void AnswerOwnership(CliHarness cli, bool verified) =>
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath(), _ => Ownership(verified));

    /// <summary>Answers the association checks and the app list of their hints.</summary>
    private static void AnswerAssociation(CliHarness cli, JsonObject answer)
    {
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.VerifyPath(), HttpStatusCode.OK, answer.ToJsonString());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
    }
}
