using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Links;
using Kyberware.Control.Features.Shared;

namespace Kyberware.Control.Infrastructure.OpenApi;

/// <summary>How long a text of a request can be, and how many items a list of it can have.</summary>
/// <remarks>
/// <para>
/// Each number is the constant that the code itself checks. Thus a stricter check changes the OpenAPI document, and the
/// comparison with the last release finds it.
/// </para>
/// <para>
/// A schema that an answer has too is not in these lists: a later release can raise a limit of a request, but the reader of an
/// answer then gets a longer text than the document permits. Such a limit is in the description of the member. For a routing
/// rule, the JSON schema of the contract tests has it too.
/// </para>
/// </remarks>
internal static class KnownLimits
{
    /// <summary>The least and the most characters of a text, or items of a list.</summary>
    internal static readonly IReadOnlyList<(Type Schema, string Member, int? Least, int? Most)> Members =
    [
        (typeof(CreateAbuseReportRequest), nameof(CreateAbuseReportRequest.Url), 1, SubmitAbuseReport.MaxUrlLength),
        (typeof(CreateAbuseReportRequest), nameof(CreateAbuseReportRequest.ReporterEmail), null, SubmitAbuseReport.MaxReporterEmailLength),
        (typeof(CreateApiKeyRequest), nameof(CreateApiKeyRequest.Name), 1, DisplayName.MaxLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.BundleId), null, AppIdentifiers.MaxLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.TeamId), AppIdentifiers.TeamIdLength, AppIdentifiers.TeamIdLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.CertFingerprints), null, AppIdentifiers.MaxFingerprints),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.PlaySigningFingerprints), null, AppIdentifiers.MaxFingerprints),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.StoreId), null, AppIdentifiers.MaxLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.StoreUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.CustomScheme), null, AppIdentifiers.MaxLength),
        (typeof(CreateAppRequest), nameof(CreateAppRequest.AppClipBundleId), null, AppIdentifiers.MaxLength),
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.Name), 1, DisplayName.MaxLength),
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.RoutingRules), null, RoutingRuleValidator.MaxRules),
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.TargetUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.DeeplinkPath), null, RoutingRuleValidator.MaxDeeplinkPathLength),
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.Tags), null, LinkWriteService.MaxTags),
        (typeof(CreateDomainRequest), nameof(CreateDomainRequest.Host), 1, HostNormalizer.MaxLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Slug), SlugPolicy.MinCustomLength, SlugPolicy.MaxLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Title), null, LinkWriteService.MaxTitleLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Description), null, LinkWriteService.MaxNoteLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.TargetUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.DeeplinkPath), null, RoutingRuleValidator.MaxDeeplinkPathLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.RoutingRules), null, RoutingRuleValidator.MaxRules),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Tags), null, LinkWriteService.MaxTags),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.ExpiredUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(CreateTenantRequest), nameof(CreateTenantRequest.Slug), SlugPolicy.MinCustomLength, SlugPolicy.MaxLength),
        (typeof(CreateTenantRequest), nameof(CreateTenantRequest.Name), 1, DisplayName.MaxLength),
        (typeof(CreateWebhookRequest), nameof(CreateWebhookRequest.Url), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(CreateWebhookRequest), nameof(CreateWebhookRequest.EventTypes), 1, null),
        (typeof(EventBatchDto), nameof(EventBatchDto.InstallId), 1, null),
        (typeof(EventBatchDto), nameof(EventBatchDto.Events), 1, EventBatchDto.MaxEventsPerBatch),
        (typeof(IssueClaimCodeRequest), nameof(IssueClaimCodeRequest.ClickId), 1, IssueClaimCode.MaxClickIdLength),
        (typeof(LoginHintRequestDto), nameof(LoginHintRequestDto.LoginKey), 1, LoginKeyHasher.MaxLoginKeyLength),
        (typeof(LoginHintRequestDto), nameof(LoginHintRequestDto.ClickId), null, IssueClaimCode.MaxClickIdLength),
        (typeof(LoginHintRequestDto), nameof(LoginHintRequestDto.Url), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(LoginHintRequestDto), nameof(LoginHintRequestDto.DeeplinkPath), null, RoutingRuleValidator.MaxDeeplinkPathLength),
        (typeof(QuarantineDecisionRequest), nameof(QuarantineDecisionRequest.Reason), 1, QuarantineLink.MaxReasonLength),
        (typeof(ResolveLinkRequestDto), nameof(ResolveLinkRequestDto.Url), 1, TargetUrlPolicy.MaxUrlLength),
        (typeof(ResolveRequestDto), nameof(ResolveRequestDto.InstallId), 1, null),
        (typeof(SimulateRequest), nameof(SimulateRequest.UserAgent), null, SimulateLink.MaxUserAgentLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.Country), null, SimulateLink.MaxFactLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.Region), null, SimulateLink.MaxFactLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.Language), null, SimulateLink.MaxFactLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.OsVersion), null, SimulateLink.MaxFactLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.AppVersion), null, SimulateLink.MaxFactLength),
        (typeof(SimulateRequest), nameof(SimulateRequest.ClickId), null, IssueClaimCode.MaxClickIdLength),
        (typeof(TriageDecisionRequest), nameof(TriageDecisionRequest.ResolutionNote), 1, TriageAbuseReport.MaxNoteLength),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.TeamId), null, AppIdentifiers.TeamIdLength),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.CertFingerprints), null, AppIdentifiers.MaxFingerprints),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.PlaySigningFingerprints), null, AppIdentifiers.MaxFingerprints),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.StoreId), null, AppIdentifiers.MaxLength),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.StoreUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.CustomScheme), null, AppIdentifiers.MaxLength),
        (typeof(UpdateAppRequest), nameof(UpdateAppRequest.AppClipBundleId), null, AppIdentifiers.MaxLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.Name), 1, DisplayName.MaxLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.RoutingRules), null, RoutingRuleValidator.MaxRules),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.TargetUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.DeeplinkPath), null, RoutingRuleValidator.MaxDeeplinkPathLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.Tags), null, LinkWriteService.MaxTags),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.Title), null, LinkWriteService.MaxTitleLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.Description), null, LinkWriteService.MaxNoteLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.TargetUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.DeeplinkPath), null, RoutingRuleValidator.MaxDeeplinkPathLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.RoutingRules), null, RoutingRuleValidator.MaxRules),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.Tags), null, LinkWriteService.MaxTags),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.ExpiredUrl), null, TargetUrlPolicy.MaxUrlLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.ChangeNote), null, LinkWriteService.MaxNoteLength),
        (typeof(UpdateOwnTenantRequest), nameof(UpdateOwnTenantRequest.Name), 1, DisplayName.MaxLength),
        (typeof(UpdateTenantRequest), nameof(UpdateTenantRequest.Name), 1, DisplayName.MaxLength),
    ];

    /// <summary>The least and the most characters of each text in a list.</summary>
    internal static readonly IReadOnlyList<(Type Schema, string Member, int? Least, int Most)> Items =
    [
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.Tags), null, LinkWriteService.MaxTagLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Tags), 1, LinkWriteService.MaxTagLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.Tags), null, LinkWriteService.MaxTagLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.Tags), 1, LinkWriteService.MaxTagLength),
    ];

    /// <summary>For an object with names that a client chooses: its most members, and the most characters of a name and of a value.</summary>
    internal static readonly IReadOnlyList<(Type Schema, string Member, int Most, int MostOfAName, int MostOfAValue)> Maps =
    [
        (typeof(CreateCampaignRequest), nameof(CreateCampaignRequest.Utm), ControlJson.MaxUtmParameters, ControlJson.MaxUtmLength, ControlJson.MaxUtmLength),
        (typeof(CreateLinkRequest), nameof(CreateLinkRequest.Utm), ControlJson.MaxUtmParameters, ControlJson.MaxUtmLength, ControlJson.MaxUtmLength),
        (typeof(UpdateCampaignRequest), nameof(UpdateCampaignRequest.Utm), ControlJson.MaxUtmParameters, ControlJson.MaxUtmLength, ControlJson.MaxUtmLength),
        (typeof(UpdateLinkRequest), nameof(UpdateLinkRequest.Utm), ControlJson.MaxUtmParameters, ControlJson.MaxUtmLength, ControlJson.MaxUtmLength),
    ];

    /// <summary>The least and the most characters of a path parameter.</summary>
    internal static readonly IReadOnlyList<(string Parameter, string Operation, int Least, int Most)> Parameters =
        [("install_id", "EraseInstallData", 1, InstallIdentifier.MaxLength)];
}
