using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /api/v1/links</c>.</summary>
public sealed record CreateLinkRequest
{
    /// <summary>Domain that will serve the link.</summary>
    public required Guid DomainId { get; init; }

    /// <summary>Custom slug, 3 to 64 characters of <c>a-z</c>, <c>0-9</c>, <c>-</c> and <c>_</c>. Omit to
    /// have one generated (8 base62 characters).</summary>
    public string? Slug { get; init; }

    /// <summary>Human readable title shown in the control plane.</summary>
    public string? Title { get; init; }

    /// <summary>Internal description.</summary>
    public string? Description { get; init; }

    /// <summary>Web fallback target used when no application can handle the link. It can be empty when the routing rules or the campaign have a target.</summary>
    public required string TargetUrl { get; init; }

    /// <summary>Path handed to the application, for example <c>/product/123</c>.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>Routing rules. Must contain exactly one default rule and it must be last.</summary>
    [AllowNull]
    public IReadOnlyList<RoutingRule> RoutingRules { get; init => field = value ?? []; } = [];

    /// <summary>Open Graph metadata for crawler previews. Falls back to the domain default.</summary>
    public OgMeta? Og { get; init; }

    /// <summary>UTM parameters appended to the web target.</summary>
    [AllowNull]
    public IReadOnlyDictionary<string, string> Utm { get; init => field = value ?? ReadOnlyDictionary<string, string>.Empty; } =
        ReadOnlyDictionary<string, string>.Empty;

    /// <summary>Campaign this link belongs to.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary>Free form tags used for filtering and search.</summary>
    [AllowNull]
    public IReadOnlyList<string> Tags { get; init => field = value ?? []; } = [];

    /// <summary>Instant the link starts serving. Before it the link answers as not found.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>Instant the link stops serving.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Where an expired link redirects instead of answering 404.</summary>
    public string? ExpiredUrl { get; init; }

    /// <summary>Whether the link is active on creation.</summary>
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
    /// the web fallback target.
    /// </summary>
    public Change<IReadOnlyList<RoutingRule>?> RoutingRules { get; init; }

    /// <summary>Replacement Open Graph metadata.</summary>
    public Change<OgMeta?> Og { get; init; }

    /// <summary>Replacement UTM parameters.</summary>
    public Change<IReadOnlyDictionary<string, string>?> Utm { get; init; }

    /// <summary>New campaign assignment. The values of the campaign are not copied into the link.</summary>
    public Change<Guid?> CampaignId { get; init; }

    /// <summary>Replacement tag list.</summary>
    public Change<IReadOnlyList<string>?> Tags { get; init; }

    /// <summary>New activation instant.</summary>
    public Change<DateTimeOffset?> StartsAt { get; init; }

    /// <summary>New expiry instant.</summary>
    public Change<DateTimeOffset?> ExpiresAt { get; init; }

    /// <summary>New expiry redirect target.</summary>
    public Change<string?> ExpiredUrl { get; init; }

    /// <summary>Activate or deactivate the link.</summary>
    public Change<bool> IsActive { get; init; }

    /// <summary>Note recorded in the link version history. It is about this change and not a member of the link.</summary>
    public string? ChangeNote { get; init; }
}

/// <summary>Representation of a link returned by the control plane.</summary>
public sealed record LinkResponse
{
    /// <summary>Link identifier as a string, because the value is a 64 bit Snowflake.</summary>
    public required string Id { get; init; }

    /// <summary>Owning tenant.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Serving domain.</summary>
    public required Guid DomainId { get; init; }

    /// <summary>Host the link is served from.</summary>
    public required string Host { get; init; }

    /// <summary>Slug within the domain.</summary>
    public required string Slug { get; init; }

    /// <summary>The full public URL, ready to paste.</summary>
    public required string ShortUrl { get; init; }

    /// <summary>URL of the QR image for this link.</summary>
    public required string QrUrl { get; init; }

    /// <summary>Human readable title.</summary>
    public string? Title { get; init; }

    /// <summary>Internal description.</summary>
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

    /// <summary>Whether the link is active.</summary>
    public required bool IsActive { get; init; }

    /// <summary>Activation instant.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>Expiry instant.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Expiry redirect target.</summary>
    public string? ExpiredUrl { get; init; }

    /// <summary>Set when the link is quarantined after an abuse report.</summary>
    public DateTimeOffset? QuarantinedAt { get; init; }

    /// <summary>Version counter, incremented on every change.</summary>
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

/// <summary>
/// One line of a bulk create request. Streamed as NDJSON so a ten thousand row batch never has to
/// be buffered whole.
/// </summary>
public sealed record BulkLinkItem
{
    /// <summary>Caller supplied correlation key, echoed back in the result line.</summary>
    public string? Ref { get; init; }

    /// <summary>The link to create.</summary>
    public required CreateLinkRequest Link { get; init; }
}

/// <summary>Result of one line of a bulk create request.</summary>
public sealed record BulkLinkResult
{
    /// <summary>Correlation key from the request line.</summary>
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

/// <summary>
/// Body of <c>POST /api/v1/links/{id}/simulate</c>. Answers "what happens for an iPhone 15 on
/// iOS 18 in Slovakia, opened from Instagram" without generating a click event.
/// </summary>
public sealed record SimulateRequest
{
    /// <summary>User agent string to classify. Alternative to the explicit fields below.</summary>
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

    /// <summary>Instant to evaluate time windows against. Defaults to now.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>Click identifier used for deterministic A/B bucketing. Defaults to a fixed sample
    /// value so repeated simulations are reproducible.</summary>
    public string? ClickId { get; init; }
}

/// <summary>Outcome of a rule simulation, including why each rule did or did not match.</summary>
public sealed record SimulateResponse
{
    /// <summary>The identifier of the rule that decides. Absent when no rule matched.</summary>
    public string? MatchedRuleId { get; init; }

    /// <summary>
    /// What the client gets: <c>web</c>, <c>store_ios</c>, <c>store_android</c>, <c>app_open</c>, <c>interstitial</c>,
    /// <c>blocked</c> or <c>not_found</c>. It is <c>not_found</c> when no rule matched, and when the rule that matched has no URL to
    /// send the client to. A later release can have more values.
    /// </summary>
    public required string Decision { get; init; }

    /// <summary>
    /// Web URL that would be produced. Absent when the decision is <c>blocked</c> or <c>not_found</c>, and when neither the rule
    /// nor the short link has a web URL.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>Deep link path that would be handed to the application.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>Store URL that would be produced, including the referrer parameter on Android.</summary>
    public string? StoreUrl { get; init; }

    /// <summary>A/B bucket derived from the click identifier, 0 to 99. The reports have this number.</summary>
    public required short AbBucket { get; init; }

    /// <summary>Name of the A/B variant that was selected. Absent when the rule that decides has no A/B test.</summary>
    public string? AbVariant { get; init; }

    /// <summary>Effective consent mode applied during evaluation.</summary>
    public required string ConsentMode { get; init; }

    /// <summary>One item for each routing rule, in their order, so a marketer can see why rule 2 lost. Empty for a link without rules.</summary>
    public required IReadOnlyList<SimulationStep> Trace { get; init; }
}

/// <summary>One historical version of a link.</summary>
public sealed record LinkVersionResponse
{
    /// <summary>Version number.</summary>
    public required int Version { get; init; }

    /// <summary>Who made the change.</summary>
    public Guid? ChangedBy { get; init; }

    /// <summary>When the change was made.</summary>
    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>Note supplied with the change.</summary>
    public string? ChangeNote { get; init; }

    /// <summary>
    /// The link as it was at this version, with the members of <c>GET /api/v1/links/{id}</c>. Absent when the control
    /// plane cannot read one of the stored values, for example a routing rule with an action that only a later release knows.
    /// </summary>
    public LinkResponse? Snapshot { get; init; }
}
