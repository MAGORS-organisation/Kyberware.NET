using System.Net;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DomainVerifierTests
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(null, 1)]
    [InlineData(29, 1)]
    [InlineData(30, 2)]
    [InlineData(59, 2)]
    [InlineData(60, 3)]
    [InlineData(600, 21)]
    [InlineData(86400, 2881)]
    public void A_wait_allows_one_check_plus_one_per_30_seconds(int? seconds, int attempts)
    {
        TimeSpan? wait = seconds is int value ? TimeSpan.FromSeconds(value) : null;

        Assert.Equal(attempts, DomainVerifier.AttemptsFor(wait));
    }

    [Fact]
    public void The_poll_interval_and_the_default_wait_are_fixed()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), DomainVerifier.PollInterval);
        Assert.Equal(TimeSpan.FromMinutes(10), DomainVerifier.DefaultWait);
    }

    [Fact]
    public async Task Without_a_wait_the_record_is_checked_once()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, DomainTestData.OwnershipPath, HttpStatusCode.OK, DomainTestData.Ownership(found: false));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        DomainResponse domain = Pending();

        OwnershipCheck check = await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), domain, waitUpTo: null, TestContext.Current.CancellationToken);

        Assert.False(check.Verified);
        Assert.False(check.TimedOut);
        Assert.Equal(1, check.Attempts);
        Assert.Same(domain, check.Domain);
        Assert.False(check.Last?.Ok);
        CapturedRequest post = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Null(post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.Empty(cli.Delays);
        Assert.Empty(cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_wait_keeps_checking_every_30_seconds_until_it_runs_out()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, DomainTestData.OwnershipPath, HttpStatusCode.OK, DomainTestData.Ownership(found: false));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        OwnershipCheck check = await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);

        Assert.False(check.Verified);
        Assert.True(check.TimedOut);
        Assert.Equal(5, check.Attempts);
        Assert.Equal(5, cli.RequestsTo(HttpMethod.Post, DomainTestData.OwnershipPath).Count);
        Assert.Equal([Poll, Poll, Poll, Poll], cli.Delays);
        Assert.Equal(
            ["· Checking for the TXT record of go.example.com every 30 seconds for up to 2 minutes. Press Ctrl+C to stop."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_found_record_stops_the_wait_and_the_domain_is_read_again()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Post,
            DomainTestData.OwnershipPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, DomainTestData.Ownership(found: false)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, DomainTestData.Ownership(found: false)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, DomainTestData.Ownership(found: true)));
        cli.Answer(HttpMethod.Get, DomainTestData.DomainPath, HttpStatusCode.OK, DomainTestData.VerifiedObject().ToJsonString());
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        OwnershipCheck check = await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);

        Assert.True(check.Verified);
        Assert.False(check.TimedOut);
        Assert.Equal(3, check.Attempts);
        Assert.True(check.Domain.IsActive);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 9, 15, 0, TimeSpan.Zero), check.Domain.OwnershipVerifiedAt);
        Assert.True(check.Last?.Ok);
        Assert.Equal([Poll, Poll], cli.Delays);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, DomainTestData.OwnershipPath);
        Assert.Equal(3, posts.Select(post => post.Headers["Idempotency-Key"]).Distinct(StringComparer.Ordinal).Count());
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainTestData.DomainPath));
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, "/api/v1/domains"));
        Assert.Equal(DomainTestData.DomainPath, cli.Requests[^1].Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_found_record_without_a_wait_also_reads_the_domain_again()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, DomainTestData.OwnershipPath, HttpStatusCode.OK, DomainTestData.Ownership(found: true));
        cli.Answer(HttpMethod.Get, DomainTestData.DomainPath, HttpStatusCode.OK, DomainTestData.VerifiedObject().ToJsonString());
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        OwnershipCheck check = await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), waitUpTo: null, TestContext.Current.CancellationToken);

        Assert.True(check.Verified);
        Assert.Equal(1, check.Attempts);
        Assert.True(check.Domain.IsActive);
        Assert.Empty(cli.Delays);
    }

    [Fact]
    public async Task Every_miss_of_a_wait_gets_a_verbose_line()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, DomainTestData.OwnershipPath, HttpStatusCode.OK, DomainTestData.Ownership(found: false));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "--verbose");

        await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "The TXT record of go.example.com is not visible yet (check 1 of 3).",
                "The TXT record of go.example.com is not visible yet (check 2 of 3).",
                "The TXT record of go.example.com is not visible yet (check 3 of 3).",
            ],
            cli.StderrLines.Where(line => line.StartsWith("The TXT record", StringComparison.Ordinal)));
        Assert.Equal(
            ["· Checking for the TXT record of go.example.com every 30 seconds for up to 1 minute. Press Ctrl+C to stop."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_single_check_writes_no_verbose_miss_line()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, DomainTestData.OwnershipPath, HttpStatusCode.OK, DomainTestData.Ownership(found: false));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "--verbose");

        await DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), waitUpTo: null, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(cli.StderrLines, line => line.StartsWith("The TXT record", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ctrl_C_during_a_wait_stops_it_with_exit_code_130()
    {
        using CliHarness cli = new();
        using CancellationTokenSource stop = new();
        int posts = 0;
        cli.AnswerWith(HttpMethod.Post, DomainTestData.OwnershipPath, _ =>
        {
            posts++;
            if (posts == 2)
            {
                stop.Cancel();
            }

            return CliHarness.JsonResponse(HttpStatusCode.OK, DomainTestData.Ownership(found: false));
        });
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        int exit = await CommandRunner.RunAsync(
            context,
            async cancellationToken =>
            {
                await DomainVerifier.CheckOwnershipAsync(
                    context, api, new DomainResolver(api), Pending(), TimeSpan.FromMinutes(10), cancellationToken);
                return ExitCodes.Success;
            },
            stop.Token);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(2, posts);
        Assert.Single(cli.Delays);
    }

    [Fact]
    public async Task A_key_that_may_not_check_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, DomainTestData.OwnershipPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => DomainVerifier.CheckOwnershipAsync(
            context, api, new DomainResolver(api), Pending(), waitUpTo: null, TestContext.Current.CancellationToken));

        AssertChangeDomains(error);
    }

    [Fact]
    public async Task The_association_check_runs_once_with_a_key_and_no_body()
    {
        using CliHarness cli = new();
        string answer = DomainTestData.VerificationObject(
                "Association file changes can take up to seven days to reach devices.",
                DomainTestData.Check("dns", "ok"),
                DomainTestData.Check("tls", "failed", "HTTPS did not answer.", "tls.unreachable"))
            .ToJsonString();
        cli.Answer(HttpMethod.Post, DomainTestData.VerifyPath, HttpStatusCode.OK, answer);
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        DomainVerificationResponse response = await DomainVerifier.CheckAssociationAsync(
            api, Active(), TestContext.Current.CancellationToken);

        CapturedRequest post = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(DomainTestData.VerifyPath, post.Uri.AbsolutePath);
        Assert.Null(post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.False(response.Ok);
        Assert.Equal(["dns", "tls"], response.Checks.Select(check => check.Kind));
    }

    [Fact]
    public async Task A_key_that_may_not_run_the_association_check_gets_the_change_domains_message()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, DomainTestData.VerifyPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => DomainVerifier.CheckAssociationAsync(api, Active(), TestContext.Current.CancellationToken));

        AssertChangeDomains(error);
    }

    private static DomainResponse Pending() => DomainTestData.Read<DomainResponse>(DomainTestData.PendingObject());

    private static DomainResponse Active() => DomainTestData.Domain();

    private static void AssertChangeDomains(CliException error)
    {
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.",
            error.Message);
        Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }
}
