using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Workspaces;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class WorkspaceGuardTests
{
    private const string Refused = "refused for the test";

    [Theory]
    [InlineData("suspend", "suspended")]
    [InlineData("delete", "deleted")]
    public async Task The_own_workspace_is_refused_without_reading_the_list(string verb, string participle)
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        Guarded guarded = await GuardedAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => guarded.CheckAsync(WorkspaceJson.Acme(), verb));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("Workspace acme operates this Kyberware server, so it cannot be " + participle + ".", error.Message);
        Assert.Equal(
            "To " + verb + " it, let another workspace operate the server first: set KYBERWARE_INSTANCE_TENANT_ID (Helm:"
                + " control.config.instanceTenantId) to that workspace's id and restart the server.",
            error.Hint);
        Assert.Empty(WorkspaceJson.ListRequests(cli));
    }

    [Fact]
    public async Task Another_workspace_than_the_own_one_passes_without_reading_the_list()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
        Guarded guarded = await GuardedAsync(cli);

        await guarded.CheckAsync(WorkspaceJson.Acme(), "delete");

        Assert.Equal([WorkspaceJson.OwnPath], cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
    }

    [Theory]
    [InlineData("suspend", "suspended")]
    [InlineData("delete", "deleted")]
    public async Task When_the_own_workspace_cannot_be_read_a_list_with_only_the_target_refuses(string verb, string participle)
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme());
        Guarded guarded = await GuardedAsync(cli, "--verbose");

        CliException error = await Assert.ThrowsAsync<CliException>(() => guarded.CheckAsync(WorkspaceJson.Acme(), verb));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(
            "Workspace acme is the only workspace of this server that is not deleted, so it cannot be " + participle
                + ": no key or sign-in would work afterwards, and nobody could manage the server.",
            error.Message);
        Assert.Equal(
            "Keep it: a Kyberware server needs one working workspace. Create its successor first with"
                + " `kyberware workspaces create <new-slug>`.",
            error.Hint);
        Assert.Contains("Could not read the workspace of this key, so the list of workspaces decides.", cli.StderrLines);
        CapturedList(cli);
    }

    [Fact]
    public async Task A_deleted_workspace_in_the_list_does_not_count_as_another_one()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Closed(), WorkspaceJson.Acme());
        Guarded guarded = await GuardedAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => guarded.CheckAsync(WorkspaceJson.Acme(), "delete"));

        Assert.StartsWith("Workspace acme is the only workspace of this server that is not deleted", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("suspended")]
    public async Task When_the_own_workspace_cannot_be_read_another_workspace_in_the_list_passes(string status)
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(status), WorkspaceJson.Acme());
        Guarded guarded = await GuardedAsync(cli);

        await guarded.CheckAsync(WorkspaceJson.Acme(), "suspend");

        CapturedList(cli);
    }

    [Fact]
    public async Task A_failed_list_ends_the_check()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        cli.AnswerWith(HttpMethod.Get, WorkspaceJson.TenantsPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));
        Guarded guarded = await GuardedAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => guarded.CheckAsync(WorkspaceJson.Acme(), "delete"));

        Assert.Equal(500, error.StatusCode);
    }

    [Fact]
    public async Task A_refused_list_is_the_resolver_s_refusal()
    {
        using CliHarness cli = new();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);
        Guarded guarded = await GuardedAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => guarded.CheckAsync(WorkspaceJson.Acme(), "delete"));

        Assert.Equal(Refused, error.Message);
    }

    [Fact]
    public async Task Cancellation_passes_through()
    {
        using CliHarness cli = new();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
        Guarded guarded = await GuardedAsync(cli);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => WorkspaceGuard.CheckAsync(
                guarded.Context,
                guarded.Api,
                guarded.Resolver,
                Read(WorkspaceJson.Acme()),
                "delete",
                cancelled.Token));
    }

    /// <summary>Fails unless the guard read the list of the workspaces that are not deleted, after the own workspace.</summary>
    private static void CapturedList(CliHarness cli)
    {
        Assert.Equal(
            [WorkspaceJson.OwnPath, WorkspaceJson.TenantsPath],
            cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.False(WorkspaceJson.IncludesDeleted(cli.Requests[1].Uri));
    }

    /// <summary>A workspace of the fake server as the CLI reads it.</summary>
    private static TenantResponse Read(JsonObject workspace) => WorkspaceFixtures.Read<TenantResponse>(workspace);

    /// <summary>The context, client and resolver of a run of <c>workspaces delete</c>, signed in to the harness's server.</summary>
    private static async Task<Guarded> GuardedAsync(CliHarness cli, params string[] options)
    {
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext(["workspaces", "delete", "acme", .. options]);
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WorkspaceResolver resolver = new(api, cause => new CliException(Refused, ExitCodes.Unauthorized, null, cause));
        return new Guarded(context, api, resolver);
    }

    /// <summary>What the guard works with.</summary>
    private sealed record Guarded(CliContext Context, KyberwareApiClient Api, WorkspaceResolver Resolver)
    {
        /// <summary>Runs the guard on a workspace of the fake server.</summary>
        public Task CheckAsync(JsonObject target, string verb) =>
            WorkspaceGuard.CheckAsync(Context, Api, Resolver, Read(target), verb, TestContext.Current.CancellationToken);
    }
}
