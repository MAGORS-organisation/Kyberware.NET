using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Overview;

/// <summary>
/// Readouts and snapshots for the tests of the overview services, built from
/// <see cref="WorkspaceFixtures"/>. <see cref="Snapshot"/> starts from an all-green owner workspace:
/// one active default domain whose checks passed, a paired iOS app with a store id and an active SDK
/// key, one link, the key in use as the only API key, no webhooks and no abuse reports.
/// </summary>
internal static class OverviewTestData
{
    /// <summary>The instant of the tests, the harness's fixed clock.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A read readout.</summary>
    public static Readout<T> Read<T>(T value) => new(ReadoutState.Read, value, null);

    /// <summary>A readout the server refused with 403.</summary>
    public static Readout<T> Forbidden<T>() => new(ReadoutState.NotVisible, default, Answer(403));

    /// <summary>A readout the server does not offer (404).</summary>
    public static Readout<T> NotReported<T>() => new(ReadoutState.NotVisible, default, Answer(404));

    /// <summary>A readout that failed with a 500.</summary>
    public static Readout<T> Failed<T>() => new(ReadoutState.Failed, default, Answer(500));

    /// <summary>A server answer with a status and no problem document.</summary>
    public static KyberwareApiException Answer(int status) => new("GET", "/api/v1/example", status, null, null);

    /// <summary>The text of an unknown item after <see cref="Failed{T}"/>.</summary>
    public static string FailedText => StatusItem.CouldNotBeRead(Answer(500));

    /// <summary>The domains readout of some domain answers.</summary>
    public static Readout<IReadOnlyList<DomainResponse>> DomainList(params JsonObject[] domains) =>
        Read<IReadOnlyList<DomainResponse>>([.. domains.Select(WorkspaceFixtures.Read<DomainResponse>)]);

    /// <summary>The apps readout of some app answers.</summary>
    public static Readout<IReadOnlyList<AppResponse>> AppList(params JsonObject[] apps) =>
        Read<IReadOnlyList<AppResponse>>([.. apps.Select(WorkspaceFixtures.Read<AppResponse>)]);

    /// <summary>The links readout of some link answers.</summary>
    public static Readout<IReadOnlyList<LinkResponse>> LinkList(params JsonObject[] links) =>
        Read<IReadOnlyList<LinkResponse>>([.. links.Select(WorkspaceFixtures.Read<LinkResponse>)]);

    /// <summary>The API keys readout of some key answers.</summary>
    public static Readout<IReadOnlyList<ApiKeyResponse>> KeyList(params JsonObject[] keys) =>
        Read<IReadOnlyList<ApiKeyResponse>>([.. keys.Select(WorkspaceFixtures.Read<ApiKeyResponse>)]);

    /// <summary>The webhooks readout of some webhook answers.</summary>
    public static Readout<IReadOnlyList<WebhookResponse>> WebhookList(params JsonObject[] webhooks) =>
        Read<IReadOnlyList<WebhookResponse>>([.. webhooks.Select(WorkspaceFixtures.Read<WebhookResponse>)]);

    /// <summary>The deliveries readout of some delivery answers.</summary>
    public static Readout<IReadOnlyList<WebhookDeliveryResponse>> DeliveryList(params JsonObject[] deliveries) =>
        Read<IReadOnlyList<WebhookDeliveryResponse>>([.. deliveries.Select(WorkspaceFixtures.Read<WebhookDeliveryResponse>)]);

    /// <summary>The abuse readout with a number of new reports.</summary>
    public static Readout<IReadOnlyList<AbuseReportDetailResponse>> ReportList(int count) =>
        Read<IReadOnlyList<AbuseReportDetailResponse>>(
            [.. Enumerable.Range(1, count).Select(number => WorkspaceFixtures.Read<AbuseReportDetailResponse>(WorkspaceFixtures.AbuseReportObject(number)))]);

    /// <summary>An SDK key finding: an active key of an app.</summary>
    public static Readout<SdkKeyFinding> Found(JsonObject app, string prefix = WorkspaceFixtures.SdkPrefix) =>
        Read<SdkKeyFinding>(new SdkKeyFinding(
            WorkspaceFixtures.Read<SdkKeyResponse>(WorkspaceFixtures.SdkKeyObject(prefix: prefix)),
            WorkspaceFixtures.Read<AppResponse>(app)));

    /// <summary>An SDK key search that found no active key.</summary>
    public static Readout<SdkKeyFinding> NoKey() => new(ReadoutState.Read, null, null);

    /// <summary>The workspace of the harness, read.</summary>
    public static Readout<TenantResponse> Tenant() => Read(WorkspaceFixtures.Read<TenantResponse>(JsonNode.Parse(CliHarness.TenantJson)!));

    /// <summary>
    /// A snapshot: every readout not given is the all-green default; <paramref name="deliveries"/> stays
    /// <see langword="null"/> (not requested) unless given.
    /// </summary>
    public static WorkspaceSnapshot Snapshot(
        Readout<IReadOnlyList<DomainResponse>>? domains = null,
        Readout<IReadOnlyList<AppResponse>>? apps = null,
        Readout<IReadOnlyList<LinkResponse>>? links = null,
        Readout<SdkKeyFinding>? sdkKey = null,
        Readout<IReadOnlyList<ApiKeyResponse>>? apiKeys = null,
        Readout<IReadOnlyList<WebhookResponse>>? webhooks = null,
        Readout<IReadOnlyList<WebhookDeliveryResponse>>? deliveries = null,
        Readout<IReadOnlyList<AbuseReportDetailResponse>>? abuseReports = null,
        Readout<TenantResponse>? tenant = null) =>
        new(
            tenant ?? Tenant(),
            domains ?? DomainList(WorkspaceFixtures.DomainObject()),
            apps ?? AppList(WorkspaceFixtures.IosAppObject()),
            links ?? LinkList(LinkFixtures.LinkObject()),
            sdkKey ?? Found(WorkspaceFixtures.IosAppObject()),
            apiKeys ?? KeyList(WorkspaceFixtures.InUseKeyObject()),
            webhooks ?? WebhookList(),
            deliveries,
            abuseReports ?? ReportList(0));
}
