using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Domain.Contracts;

/// <summary>
/// Body of <c>POST /api/v1/campaigns</c>.
/// </summary>
/// <remarks>
/// <para>
/// A campaign is a named set of values. The control plane copies them into a new short link that names the campaign and does
/// not state these values itself.
/// </para>
/// <para>
/// Nothing here is validated as strictly as a link, because a campaign is not served: the rules are
/// checked when a link is created from it, against the same validator every other link passes
/// through. A half-finished campaign is a legitimate intermediate state; a half-finished
/// link is not.
/// </para>
/// </remarks>
public sealed record CreateCampaignRequest
{
    /// <summary>Display name: 1 to 200 characters, without control characters. Two campaigns can have the same name.</summary>
    public required string Name { get; init; }

    /// <summary>UTM parameters copied into links created from this campaign.</summary>
    [AllowNull]
    public IReadOnlyDictionary<string, string> Utm { get; init => field = value ?? ReadOnlyDictionary<string, string>.Empty; } =
        ReadOnlyDictionary<string, string>.Empty;

    /// <summary>
    /// Routing rules copied into a link that supplies none of its own. If the default rule goes to the target of the campaign, it
    /// goes to the target of the link when the link has one of its own. All rules together can have at most 64 KiB of JSON.
    /// </summary>
    [AllowNull]
    public IReadOnlyList<RoutingRule> RoutingRules { get; init => field = value ?? []; } = [];

    /// <summary>Default web fallback target for links created from this campaign.</summary>
    public string? TargetUrl { get; init; }

    /// <summary>Default deep link path.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>Default Open Graph metadata.</summary>
    public OgMeta? Og { get; init; }

    /// <summary>Tags added to every link created from this campaign.</summary>
    [AllowNull]
    public IReadOnlyList<string> Tags { get; init => field = value ?? []; } = [];
}

/// <summary>
/// Body of <c>PATCH /api/v1/campaigns/{id}</c>. An absent member does not change, <c>null</c> clears the member, and another
/// value replaces it. A list or an object is replaced as a whole.
/// </summary>
/// <remarks>
/// Links that were created from the campaign keep the values that they were given.
/// </remarks>
public sealed record UpdateCampaignRequest
{
    /// <summary>New display name: 1 to 200 characters, without control characters. It cannot be cleared.</summary>
    public Change<string> Name { get; init; }

    /// <summary>Replacement UTM parameters.</summary>
    public Change<IReadOnlyDictionary<string, string>?> Utm { get; init; }

    /// <summary>Replacement routing rule set. All rules together can have at most 64 KiB of JSON.</summary>
    public Change<IReadOnlyList<RoutingRule>?> RoutingRules { get; init; }

    /// <summary>
    /// New default web fallback target. Without new routing rules, a default rule that goes to the old target goes to the new one.
    /// </summary>
    public Change<string?> TargetUrl { get; init; }

    /// <summary>New default deep link path.</summary>
    public Change<string?> DeeplinkPath { get; init; }

    /// <summary>Replacement default Open Graph metadata.</summary>
    public Change<OgMeta?> Og { get; init; }

    /// <summary>Replacement tag list.</summary>
    public Change<IReadOnlyList<string>?> Tags { get; init; }
}

/// <summary>Representation of a campaign.</summary>
public sealed record CampaignResponse
{
    /// <summary>Campaign identifier. A short link has it in <c>campaign_id</c>.</summary>
    public required Guid Id { get; init; }

    /// <summary>Campaign name.</summary>
    public required string Name { get; init; }

    /// <summary>UTM parameters.</summary>
    public required IReadOnlyDictionary<string, string> Utm { get; init; }

    /// <summary>Routing rules. A stored rule that the control plane cannot read is not in the list.</summary>
    public required IReadOnlyList<RoutingRule> RoutingRules { get; init; }

    /// <summary>Default web fallback target.</summary>
    public string? TargetUrl { get; init; }

    /// <summary>Default deep link path.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>Default Open Graph metadata.</summary>
    public required OgMeta Og { get; init; }

    /// <summary>Tags.</summary>
    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
