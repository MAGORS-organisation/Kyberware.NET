using System.Text.Json;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Analytics;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Domains;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Privacy;

namespace Kyberware.Control.Infrastructure.OpenApi;

/// <summary>The members and the query parameters whose values Kyberware defines, with these values.</summary>
/// <remarks>
/// Each list is the one that the code itself uses. The OpenAPI document closes the list of a request (<c>enum</c>) and
/// leaves the list of an answer open (<c>examples</c>), because each release can have a new value in an answer.
/// </remarks>
internal static class KnownValues
{
    private static readonly string[] ConsentModes = Names<ConsentMode>();

    /// <summary>What an SDK can send. The control plane reads each other text as an unknown platform.</summary>
    private static readonly string[] SdkPlatforms = [.. PlatformNames.All.Where(name => name != PlatformNames.From(Platform.Unknown))];

    private static readonly string[] AppPlatforms = [AppRepository.IosPlatform, AppRepository.AndroidPlatform];

    private static readonly string[] MatchTypes = [.. Enum.GetValues<MatchType>().Select(MatchTypeNames.From).Distinct(StringComparer.Ordinal)];

    private static readonly string[] CheckKinds =
        [
            DomainVerificationService.DnsKind, DomainVerificationService.TlsKind, DomainVerificationService.AasaKind,
            DomainVerificationService.AssetLinksKind,
        ];

    private static readonly string[] CheckStatuses =
        [DomainVerificationService.OkStatus, DomainVerificationService.WarningStatus, DomainVerificationService.FailedStatus];

    private static readonly string[] DomainStatuses = [new LinkDomain().TlsStatus, .. CheckStatuses];

    private static readonly string[] ReportStatuses = [AbuseReasonNames.StatusNew, .. AbuseReasonNames.ClosingStatuses];

    /// <summary>What a simulation can answer. The other names of <see cref="DecisionNames"/> are only in the click events.</summary>
    private static readonly string[] Decisions =
        [
            DecisionNames.Web, DecisionNames.StoreIos, DecisionNames.StoreAndroid, DecisionNames.AppOpen, DecisionNames.Interstitial,
            DecisionNames.Blocked, DecisionNames.NotFound,
        ];

    private static readonly string[] SimulationReasonValues =
        [
            SimulationReasons.ConditionsMet, SimulationReasons.DefaultRule, SimulationReasons.EarlierRuleMatched, SimulationReasons.NoAction,
            .. Enum.GetValues<RuleConditionField>().Except([RuleConditionField.None, RuleConditionField.Unknown]).Select(SimulationReasons.From),
        ];

    /// <summary>The members, each with its values. The last field says that a request may also have a different value.</summary>
    internal static readonly IReadOnlyList<(Type Schema, string Member, IReadOnlyList<string> Values, bool AcceptsOthers)> Members =
    [
        (typeof(AbuseReportDetailResponse), nameof(AbuseReportDetailResponse.Reason), AbuseReasonNames.Reasons, false),
        (typeof(AbuseReportDetailResponse), nameof(AbuseReportDetailResponse.Status), ReportStatuses, false),
        (typeof(AbuseReportResponse), nameof(AbuseReportResponse.Status), ReportStatuses, false),
        (typeof(ApiKeyCreatedResponse), nameof(ApiKeyCreatedResponse.Role), KyberwareRoles.All, false),
        (typeof(ApiKeyCreatedResponse), nameof(ApiKeyCreatedResponse.Scopes), KyberwareScopes.All, false),
        (typeof(ApiKeyResponse), nameof(ApiKeyResponse.Role), KyberwareRoles.All, false),
        (typeof(ApiKeyResponse), nameof(ApiKeyResponse.Scopes), KyberwareScopes.All, false),
        (typeof(AppResponse), nameof(AppResponse.Platform), AppPlatforms, false),
        (typeof(BreakdownResponse), nameof(BreakdownResponse.Dimension), AnalyticsDimensions.Names, false),
        (typeof(CreateAbuseReportRequest), nameof(CreateAbuseReportRequest.Reason), AbuseReasonNames.Reasons, false),
        (typeof(CreateApiKeyRequest), nameof(CreateApiKeyRequest.Role), KyberwareRoles.All, false),
        (typeof(CreateApiKeyRequest), nameof(CreateApiKeyRequest.Scopes), KyberwareScopes.All, false),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.Platform), AppPlatforms, false),
        (typeof(CreateDomainRequest), nameof(CreateDomainRequest.ConsentModeOverride), ConsentModes, false),
        (typeof(CreateTenantRequest), nameof(CreateTenantRequest.ConsentMode), ConsentModes, false),
        (typeof(CreateWebhookRequest), nameof(CreateWebhookRequest.EventTypes), WebhookEventTypes.All, false),
        (typeof(DomainResponse), nameof(DomainResponse.TlsStatus), DomainStatuses, false),
        (typeof(DomainResponse), nameof(DomainResponse.AasaStatus), DomainStatuses, false),
        (typeof(DomainResponse), nameof(DomainResponse.AssetlinksStatus), DomainStatuses, false),
        (typeof(DomainResponse), nameof(DomainResponse.ConsentModeOverride), ConsentModes, false),
        (typeof(DomainVerificationRecord), nameof(DomainVerificationRecord.Kind), CheckKinds, false),
        (typeof(DomainVerificationRecord), nameof(DomainVerificationRecord.Status), CheckStatuses, false),
        (typeof(EventBatchDto), nameof(EventBatchDto.Platform), SdkPlatforms, true),
        (typeof(EventDto), nameof(EventDto.Type), SdkEventNames.All, true),
        (typeof(MatchTypeSummary), nameof(MatchTypeSummary.MatchType), MatchTypes, false),
        (typeof(ResolveLinkRequestDto), nameof(ResolveLinkRequestDto.Platform), SdkPlatforms, true),
        (typeof(ResolveRequestDto), nameof(ResolveRequestDto.Platform), SdkPlatforms, true),
        (typeof(ResolveResponseDto), nameof(ResolveResponseDto.MatchType), MatchTypes, false),
        (typeof(RuleCondition), nameof(RuleCondition.Platform), PlatformNames.All, false),
        (typeof(RuleCondition), nameof(RuleCondition.Channel), ChannelNames.All, false),
        (typeof(SimulateRequest), nameof(SimulateRequest.Platform), PlatformNames.All, false),
        (typeof(SimulateRequest), nameof(SimulateRequest.Channel), ChannelNames.All, false),
        (typeof(SimulateResponse), nameof(SimulateResponse.Decision), Decisions, false),
        (typeof(SimulateResponse), nameof(SimulateResponse.ConsentMode), ConsentModes, false),
        (typeof(SimulationStep), nameof(SimulationStep.Result), [SimulationResults.Matched, SimulationResults.NotMatched, SimulationResults.NotEvaluated], false),
        (typeof(SimulationStep), nameof(SimulationStep.Reason), SimulationReasonValues, false),
        (typeof(TenantResponse), nameof(TenantResponse.Status), [.. TenantStatuses.Settable, TenantStatuses.Deleted], false),
        (typeof(TenantResponse), nameof(TenantResponse.ConsentMode), ConsentModes, false),
        (typeof(TestWebhookResponse), nameof(TestWebhookResponse.Outcome), [WebhookAttempt.Delivered, WebhookAttempt.Failed, WebhookAttempt.Unsendable], false),
        (typeof(TimeSeriesResponse), nameof(TimeSeriesResponse.Grain), AnalyticsQueryBinder.Grains, false),
        (typeof(TriageDecisionRequest), nameof(TriageDecisionRequest.Status), AbuseReasonNames.ClosingStatuses, false),
        (typeof(UpdateDomainRequest), nameof(UpdateDomainRequest.ConsentModeOverride), ConsentModes, false),
        (typeof(UpdateOwnTenantRequest), nameof(UpdateOwnTenantRequest.ConsentMode), ConsentModes, false),
        (typeof(UpdateTenantRequest), nameof(UpdateTenantRequest.ConsentMode), ConsentModes, false),
        (typeof(UpdateTenantRequest), nameof(UpdateTenantRequest.Status), TenantStatuses.Settable, false),
        (typeof(VerificationCheckResult), nameof(VerificationCheckResult.Kind), [.. CheckKinds, DomainVerificationService.OwnershipKind], false),
        (typeof(VerificationCheckResult), nameof(VerificationCheckResult.Status), CheckStatuses, false),
        (typeof(WebhookCreatedResponse), nameof(WebhookCreatedResponse.EventTypes), WebhookEventTypes.All, false),
        (typeof(WebhookDeliveryResponse), nameof(WebhookDeliveryResponse.EventType), WebhookEventTypes.All, false),
        (typeof(WebhookDeliveryResponse), nameof(WebhookDeliveryResponse.Status), [WebhookRepository.PendingStatus, WebhookRepository.DeliveredStatus, WebhookRepository.DeadStatus], false),
        (typeof(WebhookResponse), nameof(WebhookResponse.EventTypes), WebhookEventTypes.All, false),
    ];

    /// <summary>The query parameters, each with its operations. The control plane refuses a different value.</summary>
    internal static readonly IReadOnlyList<(string Parameter, IReadOnlyList<string> Values, string[] Operations)> Parameters =
    [
        ("status", ReportStatuses, ["ListTenantAbuseReports", "ListAbuseTriageQueue"]),
        ("platform", AnalyticsQueryBinder.Platforms, ["GetAnalyticsTimeSeries", "GetAnalyticsBreakdown", "GetAnalyticsFunnel", "GetAttributionQuality", "ExportAnalytics", "StreamAnalytics"]),
        ("grain", AnalyticsQueryBinder.Grains, ["GetAnalyticsTimeSeries", "ExportAnalytics"]),
        ("dimension", AnalyticsDimensions.Names, ["GetAnalyticsBreakdown", "ExportAnalytics"]),
        ("report", ExportAnalytics.Reports, ["ExportAnalytics"]),
        ("format", AnalyticsExportFormats.All, ["ExportAnalytics"]),
    ];

    private static string[] Names<TValue>()
        where TValue : struct, Enum =>
        [.. Enum.GetNames<TValue>().Select(JsonNamingPolicy.SnakeCaseLower.ConvertName)];
}
