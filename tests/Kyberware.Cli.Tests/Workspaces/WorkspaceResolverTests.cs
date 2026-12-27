using System.Net;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Workspaces;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class WorkspaceResolverTests
{
    private const string Refused = "refused for the test";

    [Fact]
    public async Task A_whole_id_is_read_directly_in_any_format()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOne(cli, WorkspaceJson.Acme());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync(
            "{" + WorkspaceJson.AcmeId.ToUpperInvariant() + "}",
            TestContext.Current.CancellationToken);

        Assert.Equal("acme", workspace.Slug);
        CapturedRequest read = Assert.Single(cli.Requests);
        Assert.Equal(WorkspaceJson.TenantPath(WorkspaceJson.AcmeId), read.Uri.AbsolutePath);
    }

    [Fact]
    public async Task An_unknown_whole_id_is_not_found_with_the_answer_inside()
    {
        using CliHarness cli = new();
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, WorkspaceJson.AcmeId);

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no workspace with the id " + WorkspaceJson.AcmeId + ".", error.Message);
        Assert.Equal(WorkspaceProblems.ListHint, error.Hint);
        Assert.Equal(404, Assert.IsType<KyberwareApiException>(error.InnerException).StatusCode);
    }

    [Fact]
    public async Task A_refused_read_of_a_whole_id_is_the_command_s_refusal()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantPath(WorkspaceJson.AcmeId));
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, WorkspaceJson.AcmeId);

        Assert.Equal(Refused, error.Message);
        Assert.Equal(403, Assert.IsType<KyberwareApiException>(error.InnerException).StatusCode);
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("ACME")]
    [InlineData("ａｃｍｅ")]
    [InlineData(" acme ")]
    public async Task A_slug_is_found_in_the_list_with_the_deleted_workspaces(string reference)
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(), WorkspaceJson.Closed());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync(reference, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(WorkspaceJson.AcmeId), workspace.Id);
        CapturedRequest list = Assert.Single(cli.Requests);
        Assert.True(WorkspaceJson.IncludesDeleted(list.Uri));
    }

    [Fact]
    public async Task A_deleted_workspace_is_found_so_the_command_can_say_so()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Closed());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync("closed-shop", TestContext.Current.CancellationToken);

        Assert.True(WorkspaceStatus.IsDeleted(workspace));
    }

    [Theory]
    [InlineData("0a31c9d2")]
    [InlineData("0A31C9D2")]
    [InlineData("7f0a31c9d2")]
    [InlineData("4e7f-0a31c9d2")]
    public async Task The_last_hex_digits_of_an_id_name_one_workspace(string reference)
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(
            cli,
            WorkspaceJson.Acme(),
            WorkspaceJson.Workspace(WorkspaceJson.AcmeTwinId, "acme-eu", "Acme EU"));
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync(reference, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(WorkspaceJson.AcmeId), workspace.Id);
    }

    [Fact]
    public async Task Ids_that_end_alike_are_listed_whole()
    {
        using CliHarness cli = new();
        const string Other = "0193b115-0000-7000-8000-00000a31c9d2";
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme(), WorkspaceJson.Workspace(Other, "acme-us", "Acme US"));
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, "0A31C9D2");

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Several workspaces have ids that end with 0A31C9D2: " + WorkspaceJson.AcmeId + ", " + Other + ".", error.Message);
        Assert.Equal("Name the workspace by its whole id.", error.Hint);
    }

    [Fact]
    public async Task The_first_digits_of_an_id_match_nothing()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, "0193b114");

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no workspace 0193b114 on this server.", error.Message);
        Assert.Equal(WorkspaceProblems.ListHint, error.Hint);
    }

    [Fact]
    public async Task A_slug_that_looks_like_a_short_id_wins()
    {
        using CliHarness cli = new();
        const string HexId = "0193b6a0-2c4d-7e5f-8a1b-0000000000aa";
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme(), WorkspaceJson.Workspace(HexId, "0a31c9d2", "Hex"));
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync("0a31c9d2", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(HexId), workspace.Id);
    }

    [Theory]
    [InlineData("c9d2")]
    [InlineData("c9d20")]
    [InlineData("shop")]
    public async Task A_text_too_short_for_a_short_id_is_a_slug_that_is_not_found(string reference)
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, reference);

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no workspace " + reference + " on this server.", error.Message);
    }

    [Fact]
    public async Task A_typed_key_is_never_repeated_in_the_not_found_message()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme());
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, CliHarness.ApiKey);

        Assert.Equal("There is no workspace " + ApiKeyShape.Redacted + " on this server.", error.Message);
    }

    [Fact]
    public async Task A_workspace_behind_500_older_ones_is_found_by_its_slug()
    {
        using CliHarness cli = new();
        cli.AnswerPages(WorkspaceJson.TenantsPath, [.. WorkspaceJson.Many(500), WorkspaceJson.Acme()]);
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync("acme", TestContext.Current.CancellationToken);

        Assert.Equal(WorkspaceJson.AcmeId, workspace.Id.ToString("D"));
        Assert.Equal(3, WorkspaceJson.ListRequests(cli).Count);
        Assert.All(WorkspaceJson.ListRequests(cli), request => Assert.True(WorkspaceJson.IncludesDeleted(request.Uri)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_reference_is_a_usage_error_without_a_request(string reference)
    {
        using CliHarness cli = new();
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, reference);

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the workspace by its slug or id, for example acme.", error.Message);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_refused_list_is_the_command_s_refusal()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);
        WorkspaceResolver resolver = await ResolverAsync(cli);

        CliException error = await FailAsync(resolver, "acme");

        Assert.Equal(Refused, error.Message);
    }

    [Fact]
    public async Task Each_list_is_read_once()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Default(), WorkspaceJson.Closed()], [WorkspaceJson.Default()]);
        WorkspaceResolver resolver = await ResolverAsync(cli);

        IReadOnlyList<TenantResponse> all = await resolver.ListAsync(includeDeleted: true, TestContext.Current.CancellationToken);
        _ = await resolver.ResolveAsync("closed-shop", TestContext.Current.CancellationToken);
        _ = await resolver.ResolveAsync("default", TestContext.Current.CancellationToken);
        IReadOnlyList<TenantResponse> active = await resolver.ListAsync(includeDeleted: false, TestContext.Current.CancellationToken);
        _ = await resolver.ListAsync(includeDeleted: false, TestContext.Current.CancellationToken);

        Assert.Equal(2, all.Count);
        Assert.Equal("default", Assert.Single(active).Slug);
        List<CapturedRequest> lists = WorkspaceJson.ListRequests(cli);
        Assert.Equal(2, lists.Count);
        Assert.True(WorkspaceJson.IncludesDeleted(lists[0].Uri));
        Assert.False(WorkspaceJson.IncludesDeleted(lists[1].Uri));
        Assert.Equal("?limit=200", lists[1].Uri.Query);
    }

    [Fact]
    public async Task A_rate_limited_list_is_read_again()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            WorkspaceJson.TenantsPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(1)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.List(WorkspaceJson.Acme())));
        WorkspaceResolver resolver = await ResolverAsync(cli);

        TenantResponse workspace = await resolver.ResolveAsync("acme", TestContext.Current.CancellationToken);

        Assert.Equal("acme", workspace.Slug);
        Assert.Equal(2, WorkspaceJson.ListRequests(cli).Count);
        Assert.Contains(TimeSpan.FromSeconds(1), cli.Delays);
    }

    [Fact]
    public async Task The_own_workspace_is_read_from_its_own_path()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        KyberwareApiClient api = (await SignedInAsync(cli, "workspace", "show")).Api;

        TenantResponse own = await WorkspaceResolver.GetOwnAsync(api, TestContext.Current.CancellationToken);

        Assert.Equal("acme", own.Slug);
        Assert.Equal(WorkspaceJson.OwnPath, Assert.Single(cli.Requests).Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_own_workspace_is_refused_as_such()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        KyberwareApiClient api = (await SignedInAsync(cli, "workspace", "show")).Api;

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => WorkspaceResolver.GetOwnAsync(api, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key may not read the workspace: that needs a key with the tenants:read scope.", error.Message);
        Assert.NotNull(error.Access);
    }

    [Fact]
    public async Task An_own_workspace_the_server_no_longer_has_is_not_found()
    {
        using CliHarness cli = new();
        WorkspaceJson.Problem(cli, HttpMethod.Get, WorkspaceJson.OwnPath, HttpStatusCode.NotFound, "not-found");
        KyberwareApiClient api = (await SignedInAsync(cli, "workspace", "show")).Api;

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => WorkspaceResolver.GetOwnAsync(api, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("The server no longer has the workspace of this key.", error.Message);
        Assert.Equal("Check the sign-in with `kyberware whoami`.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_failed_read_of_the_own_workspace_is_null_with_a_verbose_line(HttpStatusCode status)
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, WorkspaceJson.OwnPath, _ => WorkspaceFixtures.StatusResponse(status));
        (CliContext context, KyberwareApiClient api) = await SignedInAsync(cli, "workspaces", "list", "--verbose");

        TenantResponse? own = await WorkspaceResolver.TryGetOwnAsync(context, api, "The read failed.", TestContext.Current.CancellationToken);

        Assert.Null(own);
        Assert.Contains("The read failed.", cli.StderrLines);
    }

    [Fact]
    public async Task Without_verbose_a_failed_read_of_the_own_workspace_is_silent()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        (CliContext context, KyberwareApiClient api) = await SignedInAsync(cli, "workspaces", "list");

        TenantResponse? own = await WorkspaceResolver.TryGetOwnAsync(context, api, "The read failed.", TestContext.Current.CancellationToken);

        Assert.Null(own);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task A_server_out_of_reach_is_a_failed_read_of_the_own_workspace_too()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceJson.OwnPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));
        (CliContext context, KyberwareApiClient api) = await SignedInAsync(cli, "workspaces", "list");

        TenantResponse? own = await WorkspaceResolver.TryGetOwnAsync(context, api, "The read failed.", TestContext.Current.CancellationToken);

        Assert.Null(own);
    }

    [Fact]
    public async Task Cancellation_of_the_read_of_the_own_workspace_passes_through()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        (CliContext context, KyberwareApiClient api) = await SignedInAsync(cli, "workspaces", "list");
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => WorkspaceResolver.TryGetOwnAsync(context, api, "The read failed.", cancelled.Token));
    }

    /// <summary>A resolver over the harness's server whose refusals read <see cref="Refused"/>.</summary>
    private static async Task<WorkspaceResolver> ResolverAsync(CliHarness cli)
    {
        KyberwareApiClient api = (await SignedInAsync(cli, "workspace", "show")).Api;
        return new WorkspaceResolver(api, cause => new CliException(Refused, ExitCodes.Unauthorized, null, cause));
    }

    /// <summary>Signs the default profile in and returns a context of the command line and its API client.</summary>
    private static async Task<(CliContext Context, KyberwareApiClient Api)> SignedInAsync(CliHarness cli, params string[] args)
    {
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext(args);
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return (context, context.CreateApiClient(profile));
    }

    private static Task<CliException> FailAsync(WorkspaceResolver resolver, string reference) =>
        Assert.ThrowsAsync<CliException>(() => resolver.ResolveAsync(reference, TestContext.Current.CancellationToken));
}
