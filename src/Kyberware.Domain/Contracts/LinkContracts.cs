using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /api/v1/links</c>.</summary>
public sealed record CreateLinkRequest
{
    /// <summary>The domain of the short link.</summary>
    public required Guid DomainId { get; init; }

    /// <summary>
    /// The slug: 3 to 64 characters of <c>a-z</c>, <c>0-9</c>, <c>-</c> and <c>_</c>. Without it, the control plane
    /// makes one with 8 characters.
    /// </summary>
    public string? Slug { get; init; }

    /// <summary>
    /// The title. The preview of the short link has it when neither <c>og</c> nor <c>default_og</c> of the domain has a title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>A note for your team. Visitors do not see it.</summary>
    public string? Description { get; init; }

    /// <summary>Web fallback target used when no application can handle the link. It can be empty when the routing rules or the campaign have a target.</summary>
    public required string TargetUrl { get; init; }

    /// <summary>Path handed to the application, for example <c>/product/123</c>.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>
    /// Routing rules. Must contain exactly one default rule and it must be last. All rules together can have at most 64 KiB of
    /// JSON.
    /// </summary>
    [AllowNull]
    public IReadOnlyList<RoutingRule> RoutingRules { get; init => field = value ?? []; } = [];

    /// <summary>
    /// Open Graph metadata for the preview of the short link. The preview takes each member that is not here from
    /// <c>default_og</c> of the domain.
    /// </summary>
    public OgMeta? Og { get; init; }

    /// <summary>
    /// UTM parameters appended to the web target. With <c>campaign_id</c>, the ones of the campaign count for the limit too.
    /// </summary>
    [AllowNull]
    public IReadOnlyDictionary<string, string> Utm { get; init => field = value ?? ReadOnlyDictionary<string, string>.Empty; } =
        ReadOnlyDictionary<string, string>.Empty;

    /// <summary>The campaign of the short link. Its values fill the members that this request does not have.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary>
    /// Free form tags used for filtering and search. The control plane stores them in lower case. With <c>campaign_id</c>, the
    /// tags of the campaign count too.
    /// </summary>
    [AllowNull]
    public IReadOnlyList<string> Tags { get; init => field = value ?? []; } = [];

    /// <summary>When the short link starts to work. Before this time, it answers <c>404</c>.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>When the short link stops to work.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>
    /// The target of a short link after <c>expires_at</c>. Without it, the short link then answers <c>404</c>.
    /// </summary>
    public string? ExpiredUrl { get; init; }

    /// <summary>Whether the short link works.</summary>
    [DefaultValue(true)]
    public bool IsActive { get; init; } = true;
}

/// <summary>
/// Body of <c>PATCH /api/v1/links/{id}</c>. An absent member does not change, <c>null</c> clears the member, and another
/// value replaces it. A list or an object is replaced as a whole.
/// </summary>
public sealed record UpdateLinkRequest
{
    /// <summary>New title.</summary>
    public Change<string?> Title { get; init; }

    /// <summary>New description.</summary>
    public Change<string?> Description { get; init; }

    /// <summary>
    /// New web fallback target. Re-validated against the safety policy. It cannot be null. It can be empty only together with
    /// routing rules that have a target, as for a new link. Without new routing rules, a default rule that goes to the old target
    /// goes to the new one.
    /// </summary>
    public Change<string> TargetUrl { get; init; }

    /// <summary>New deep link path.</summary>
    public Change<string?> DeeplinkPath { get; init; }

    /// <summary>
    /// Replacement routing rule set. Validated as a whole, not merged. Without rules, each client gets
    /// the web fallback target. All rules together can have at most 64 KiB of JSON.
    /// </summary>
    public Change<IReadOnlyList<RoutingRule>?> RoutingRules { get; init; }

    /// <summary>Replacement Open Graph metadata.</summary>
    public Change<OgMeta?> Og { get; init; }

    /// <summary>Replacement UTM parameters.</summary>
    public Change<IReadOnlyDictionary<string, string>?> Utm { get; init; }

    /// <summary>The campaign of the short link. The values of the campaign are not copied into the short link.</summary>
    public Change<Guid?> CampaignId { get; init; }

    /// <summary>Replacement tag list.</summary>
    public Change<IReadOnlyList<string>?> Tags { get; init; }

    /// <summary>When the short link starts to work.</summary>
    public Change<DateTimeOffset?> StartsAt { get; init; }

    /// <summary>When the short link stops to work.</summary>
    public Change<DateTimeOffset?> ExpiresAt { get; init; }

    /// <summary>The target of the short link after <c>expires_at</c>.</summary>
    public Change<string?> ExpiredUrl { get; init; }

    /// <summary>Whether the short link works.</summary>
    public Change<bool> IsActive { get; init; }

    /// <summary>A note about this change, for the list of the versions. The short link does not have it.</summary>
    public string? ChangeNote { get; init; }
}

/// <summary>A short link.</summary>
public sealed record LinkResponse
{
    /// <summary>The identifier of the short link. It is a text, because the number has 64 bits.</summary>
    public required string Id { get; init; }

    /// <summary>Owning tenant.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>The domain of the short link.</summary>
    public required Guid DomainId { get; init; }

    /// <summary>The host of the domain.</summary>
    public required string Host { get; init; }

    /// <summary>The slug.</summary>
    public required string Slug { get; init; }

    /// <summary>The full URL of the short link.</summary>
    public required string ShortUrl { get; init; }

    /// <summary>The URL of the QR code of the short link.</summary>
    public required string QrUrl { get; init; }

    /// <summary>
    /// The title. The preview of the short link has it when neither <c>og</c> nor <c>default_og</c> of the domain has a title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>A note for your team. Visitors do not see it.</summary>
    public string? Description { get; init; }

    /// <summary>Web fallback target. Absent when only the routing rules have a target.</summary>
    public string? TargetUrl { get; init; }

    /// <summary>Deep link path handed to the application.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>
    /// Routing rules in evaluation order. Empty when the control plane cannot read the stored rules. Such a link answers 404.
    /// </summary>
    public required IReadOnlyList<RoutingRule> RoutingRules { get; init; }

    /// <summary>Open Graph metadata.</summary>
    public required OgMeta Og { get; init; }

    /// <summary>UTM parameters.</summary>
    public required IReadOnlyDictionary<string, string> Utm { get; init; }

    /// <summary>
    /// The campaign of the link. The link keeps this identifier when somebody deletes the campaign. The campaign then
    /// answers 404.
    /// </summary>
    public Guid? CampaignId { get; init; }

    /// <summary>Tags.</summary>
    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>
    /// Whether somebody switched the short link on. A short link with <c>true</c> can still be expired or in
    /// quarantine.
    /// </summary>
    public required bool IsActive { get; init; }

    /// <summary>When the short link starts to work.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>When the short link stops to work.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The target of the short link after <c>expires_at</c>.</summary>
    public string? ExpiredUrl { get; init; }

    /// <summary>When the short link was put into quarantine. Absent when it is not in quarantine.</summary>
    public DateTimeOffset? QuarantinedAt { get; init; }

    /// <summary>The number of the version. Each change makes a new one.</summary>
    public required int Version { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Instant of the last change.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A page of results plus the cursor needed to fetch the next one.</summary>
/// <typeparam name="T">Item type carried by the page.</typeparam>
public sealed record PagedResponse<T>
{
    /// <summary>The items on this page.</summary>
    public required IReadOnlyList<T> Items { get; init; }

    /// <summary>
    /// The value to send as <c>cursor</c> for the next page. Absent on the last page.
    /// </summary>
    public string? NextCursor { get; init; }
}

/// <summary>One line of the body of <c>POST /api/v1/links/bulk</c>.</summary>
public sealed record BulkLinkItem
{
    /// <summary>A value of your own. The line of the answer has it too.</summary>
    public string? Ref { get; init; }

    /// <summary>The link to create.</summary>
    public required CreateLinkRequest Link { get; init; }
}

/// <summary>The result of one line of <c>POST /api/v1/links/bulk</c>.</summary>
public sealed record BulkLinkResult
{
    /// <summary>The value of your own from the line of the request.</summary>
    public string? Ref { get; init; }

    /// <summary>Whether the line succeeded.</summary>
    public required bool Ok { get; init; }

    /// <summary>Created link identifier when <c>ok</c> is <c>true</c>.</summary>
    public string? Id { get; init; }

    /// <summary>Short URL when <c>ok</c> is <c>true</c>.</summary>
    public string? ShortUrl { get; init; }

    /// <summary>Problem type URI, the same value as the <c>type</c> member of a problem document, when
    /// the line failed.</summary>
    public string? Error { get; init; }

    /// <summary>Human readable failure detail.</summary>
    public string? Detail { get; init; }
}

/// <summary>The stored answer of <c>POST /api/v1/links/bulk</c>, for a repeated request with the same <c>Idempotency-Key</c>.</summary>
public sealed record BulkImportSummary
{
    /// <summary>The number of short links that the first request created.</summary>
    public required int Created { get; init; }

    /// <summary>The number of its lines that failed.</summary>
    public required int Failed { get; init; }
}

/// <summary>
/// Body of <c>POST /api/v1/links/{id}/simulate</c>: the client of the simulation, for example an iPhone in Slovakia
/// that opens the short link from Instagram.
/// </summary>
public sealed record SimulateRequest
{
    /// <summary>The user agent of the client. The control plane reads from it what the other members do not say.</summary>
    public string? UserAgent { get; init; }

    /// <summary>Platform override: <c>ios</c>, <c>android</c>, <c>desktop</c>, <c>other</c> or <c>unknown</c>.</summary>
    public string? Platform { get; init; }

    /// <summary>ISO 3166-1 alpha-2 country code.</summary>
    public string? Country { get; init; }

    /// <summary>Region within the country.</summary>
    public string? Region { get; init; }

    /// <summary>Primary language subtag, for example <c>sk</c>.</summary>
    public string? Language { get; init; }

    /// <summary>Operating system version.</summary>
    public string? OsVersion { get; init; }

    /// <summary>Host application version.</summary>
    public string? AppVersion { get; init; }

    /// <summary>Channel name, for example <c>in_app_ig</c>.</summary>
    public string? Channel { get; init; }

    /// <summary>The time of the click, for a routing rule with <c>time_window</c>. Without it, the time is now.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>
    /// The identifier of the click, for an A/B test. Without it, each simulation has the same one, so its result does
    /// not change.
    /// </summary>
    public string? ClickId { get; init; }
}

/// <summary>What the routing rules of a short link choose for a client, and why.</summary>
public sealed record SimulateResponse
{
    /// <summary>The identifier of the rule that decides. Absent when no rule matched.</summary>
    public string? MatchedRuleId { get; init; }

    /// <summary>
    /// What the rules choose: <c>web</c>, <c>store_ios</c>, <c>store_android</c>, <c>app_open</c>, <c>interstitial</c>,
    /// <c>blocked</c> or <c>not_found</c>. It is <c>not_found</c> when no rule matched, and when the rule that matched has no URL to
    /// send the client to. A later release can have more values.
    /// </summary>
    public required string Decision { get; init; }

    /// <summary>
    /// The web URL for the client. Absent when the client gets nothing (<c>blocked</c>, <c>not_found</c>), and when
    /// neither the rule nor the short link has a web URL.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>The deep link path for the application. Absent when the client gets nothing.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>The URL in the store. For Android, it has the parameter for the install referrer.</summary>
    public string? StoreUrl { get; init; }

    /// <summary>The A/B bucket of the click, 0 to 99. The reports have this number.</summary>
    public required short AbBucket { get; init; }

    /// <summary>Name of the A/B variant that was selected. Absent when the rule that decides has no A/B test.</summary>
    public string? AbVariant { get; init; }

    /// <summary>The consent mode that is in force for this client.</summary>
    public required string ConsentMode { get; init; }

    /// <summary>
    /// What the simulation did with each routing rule, in their order. Empty for a short link without rules.
    /// </summary>
    public required IReadOnlyList<SimulationStep> Trace { get; init; }
}

/// <summary>One version of a short link.</summary>
public sealed record LinkVersionResponse
{
    /// <summary>The number of the version.</summary>
    public required int Version { get; init; }

    /// <summary>
    /// The identifier of the API key or of the person that made the change, when the control plane knows it.
    /// </summary>
    public Guid? ChangedBy { get; init; }

    /// <summary>When the change was made.</summary>
    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>The <c>change_note</c> of the change.</summary>
    public string? ChangeNote { get; init; }

    /// <summary>
    /// The link as it was at this version, with the members of <c>GET /api/v1/links/{id}</c>. Absent when the control
    /// plane cannot read one of the stored values, for example a routing rule with an action that only a later release knows.
    /// </summary>
    public LinkResponse? Snapshot { get; init; }
}
