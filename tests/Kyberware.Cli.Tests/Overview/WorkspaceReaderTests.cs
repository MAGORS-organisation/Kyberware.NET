using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Status;
using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Overview;

public sealed class WorkspaceReaderTests
{
    [Fact]
    public async Task Reads_the_workspace_in_a_fixed_order_with_gets_only()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken);

        Assert.Equal(StatusTestSupport.GreenRequests, StatusTestSupport.Requests(cli));
        StatusTestSupport.AssertReadsOnly(cli);
        cli.AssertBearerOnEveryRequest();
        Assert.Equal("acme", snapshot.Tenant.Value!.Slug);
        Assert.Equal(WorkspaceFixtures.Host, Assert.Single(snapshot.Domains.Value!).Host);
        Assert.Equal(WorkspaceFixtures.Bundle, Assert.Single(snapshot.Apps.Value!).BundleId);
        Assert.Equal(LinkFixtures.Slug, Assert.Single(snapshot.Links.Value!).Slug);
        SdkKeyFinding found = Assert.IsType<SdkKeyFinding>(snapshot.SdkKey.Value);
        Assert.Equal(WorkspaceFixtures.SdkPrefix, found.Key.Prefix);
        Assert.Equal(Guid.Parse(WorkspaceFixtures.IosAppId), found.App.Id);
        Assert.Equal(WorkspaceFixtures.InUseKeyName, Assert.Single(snapshot.ApiKeys!.Value!).Name);
        Assert.Single(snapshot.Webhooks!.Value!);
        Assert.Single(snapshot.Deliveries!.Value!);
        Assert.Empty(snapshot.AbuseReports!.Value!);
        ReadoutState[] states = [snapshot.Tenant.State, snapshot.Domains.State, snapshot.Apps.State, snapshot.Links.State, snapshot.SdkKey.State];
        Assert.All(states, state => Assert.Equal(ReadoutState.Read, state));
    }

    [Fact]
    public async Task Without_the_health_checks_only_the_setup_reads_are_made()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Equal(StatusTestSupport.GreenRequests[..5], StatusTestSupport.Requests(cli));
        Assert.Null(snapshot.ApiKeys);
        Assert.Null(snapshot.Webhooks);
        Assert.Null(snapshot.Deliveries);
        Assert.Null(snapshot.AbuseReports);
    }

    [Fact]
    public async Task The_sdk_key_search_stops_at_the_first_active_key()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject(), ExtraApp(3));
        StatusTestSupport.AnswerSdkKeys(cli, WorkspaceFixtures.IosAppId, WorkspaceFixtures.RevokedSdkKeyObject());
        StatusTestSupport.AnswerSdkKeys(
            cli,
            WorkspaceFixtures.AndroidAppId,
            WorkspaceFixtures.SdkKeyObject(appId: WorkspaceFixtures.AndroidAppId));
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Equal(
            [WorkspaceFixtures.SdkKeysPath(), WorkspaceFixtures.SdkKeysPath(WorkspaceFixtures.AndroidAppId)],
            SdkKeyRequests(cli));
        SdkKeyFinding found = Assert.IsType<SdkKeyFinding>(snapshot.SdkKey.Value);
        Assert.Equal(Guid.Parse(WorkspaceFixtures.AndroidAppId), found.App.Id);
        Assert.True(found.Key.IsActive);
    }

    [Fact]
    public async Task The_sdk_key_search_reads_at_most_ten_apps()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        JsonObject[] apps = [.. Enumerable.Range(1, 11).Select(ExtraApp)];
        WorkspaceFixtures.AnswerApps(cli, apps);
        for (int number = 1; number <= 10; number++)
        {
            StatusTestSupport.AnswerSdkKeys(cli, WorkspaceFixtures.NumberedId(number));
        }

        StatusTestSupport.AnswerSdkKeys(
            cli,
            WorkspaceFixtures.NumberedId(11),
            WorkspaceFixtures.SdkKeyObject(appId: WorkspaceFixtures.NumberedId(11)));
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Equal(
            [.. Enumerable.Range(1, 10).Select(number => WorkspaceFixtures.SdkKeysPath(WorkspaceFixtures.NumberedId(number)))],
            SdkKeyRequests(cli));
        Assert.Equal(ReadoutState.Read, snapshot.SdkKey.State);
        Assert.Null(snapshot.SdkKey.Value);
    }

    [Fact]
    public async Task A_refused_key_list_ends_the_search_as_not_visible()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject(), WorkspaceFixtures.AndroidAppObject());
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.SdkKeysPath(), HttpStatusCode.Forbidden);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Equal([WorkspaceFixtures.SdkKeysPath()], SdkKeyRequests(cli));
        Assert.Equal(ReadoutState.NotVisible, snapshot.SdkKey.State);
        Assert.Equal(403, Assert.IsType<KyberwareApiException>(snapshot.SdkKey.Error).StatusCode);
    }

    [Fact]
    public async Task Apps_that_cannot_be_read_pass_their_state_to_the_sdk_key_search()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AppsPath, HttpStatusCode.Forbidden);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot refused = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AppsPath, HttpStatusCode.InternalServerError);
        WorkspaceSnapshot failed = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Empty(SdkKeyRequests(cli));
        Assert.Equal(ReadoutState.NotVisible, refused.Apps.State);
        Assert.Equal(ReadoutState.NotVisible, refused.SdkKey.State);
        Assert.Same(refused.Apps.Error, refused.SdkKey.Error);
        Assert.Equal(ReadoutState.Read, refused.Links.State);
        Assert.Equal(ReadoutState.Failed, failed.Apps.State);
        Assert.Equal(ReadoutState.Failed, failed.SdkKey.State);
    }

    [Fact]
    public async Task No_app_means_no_sdk_key_request_and_no_key()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerApps(cli);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Empty(SdkKeyRequests(cli));
        Assert.Equal(ReadoutState.Read, snapshot.SdkKey.State);
        Assert.Null(snapshot.SdkKey.Value);
    }

    [Fact]
    public async Task Deliveries_are_only_requested_when_an_active_webhook_is_listed()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerWebhooks(cli);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot none = await reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken);
        StatusTestSupport.AnswerWebhooks(cli, WorkspaceFixtures.WebhookObject(isActive: false));
        WorkspaceSnapshot inactive = await reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.Forbidden);
        WorkspaceSnapshot refused = await reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == WorkspaceFixtures.DeliveriesPath);
        Assert.Null(none.Deliveries);
        Assert.Null(inactive.Deliveries);
        Assert.Null(refused.Deliveries);
        Assert.Equal(ReadoutState.NotVisible, refused.Webhooks!.State);
    }

    [Fact]
    public async Task Secondary_reads_that_fail_or_are_refused_do_not_stop_the_others()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.DomainsPath, HttpStatusCode.InternalServerError);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.LinksPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.NotFound);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AbuseReportsPath, HttpStatusCode.TooManyRequests);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot snapshot = await reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken);

        Assert.Equal(StatusTestSupport.GreenRequests, StatusTestSupport.Requests(cli));
        Assert.Equal(ReadoutState.Failed, snapshot.Domains.State);
        Assert.Equal(500, Assert.IsType<KyberwareApiException>(snapshot.Domains.Error).StatusCode);
        Assert.Equal(ReadoutState.NotVisible, snapshot.Links.State);
        Assert.False(snapshot.Links.IsNotReported);
        Assert.Equal(ReadoutState.NotVisible, snapshot.ApiKeys!.State);
        Assert.True(snapshot.ApiKeys.IsNotReported);
        Assert.Equal(ReadoutState.Failed, snapshot.AbuseReports!.State);
        Assert.Equal(ReadoutState.Read, snapshot.Apps.State);
        Assert.Equal(ReadoutState.Read, snapshot.Webhooks!.State);
    }

    [Fact]
    public async Task A_refused_or_unknown_workspace_is_not_visible()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.Forbidden);
        WorkspaceReader reader = await CreateAsync(cli);

        WorkspaceSnapshot refused = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.NotFound);
        WorkspaceSnapshot unknown = await reader.ReadAsync(includeHealth: false, TestContext.Current.CancellationToken);

        Assert.Equal(ReadoutState.NotVisible, refused.Tenant.State);
        Assert.Null(refused.Tenant.Value);
        Assert.Equal(ReadoutState.NotVisible, unknown.Tenant.State);
        Assert.Equal(ReadoutState.Read, unknown.Domains.State);
    }

    [Fact]
    public async Task Another_failure_of_the_workspace_read_stops()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.InternalServerError);
        WorkspaceReader reader = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken));

        Assert.Equal(500, error.StatusCode);
        Assert.Equal(["GET /api/v1/tenants/me"], StatusTestSupport.Requests(cli));
    }

    [Fact]
    public async Task A_refused_credential_stops_at_once()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AppsPath, HttpStatusCode.Unauthorized);
        WorkspaceReader reader = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken));

        Assert.Equal(401, error.StatusCode);
        Assert.Equal(StatusTestSupport.GreenRequests[..3], StatusTestSupport.Requests(cli));
    }

    [Fact]
    public async Task A_read_without_an_answer_stops()
    {
        using CliHarness cli = new();
        StatusTestSupport.AnswerGreen(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceFixtures.LinksPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));
        WorkspaceReader reader = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => reader.ReadAsync(includeHealth: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(StatusTestSupport.GreenRequests[..4], StatusTestSupport.Requests(cli));
    }

    private static async Task<WorkspaceReader> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return new WorkspaceReader(api);
    }

    /// <summary>The paths of the SDK key lists that were read, in order.</summary>
    private static string[] SdkKeyRequests(CliHarness cli) =>
        [.. cli.Requests.Select(request => request.Uri.AbsolutePath).Where(path => path.EndsWith("/sdk-keys", StringComparison.Ordinal))];

    /// <summary>An iOS app with a numbered id and bundle id, paired with the default domain.</summary>
    private static JsonObject ExtraApp(int number) =>
        WorkspaceFixtures.IosAppObject(
            "com.example.app" + number.ToString(CultureInfo.InvariantCulture),
            WorkspaceFixtures.NumberedId(number));
}
