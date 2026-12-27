using System.Collections.ObjectModel;

using Kyberware.Cli.Links;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// Compares the members of a link the way the server stores them, for <c>kyberware links edit</c>:
/// whether a request would change anything (the server adds a version even for a write that changes
/// nothing, so such a write is not sent), and which members a write changed.
/// </summary>
/// <remarks>
/// Strings are compared trimmed, with an empty string counting as absent; tags lower-cased, trimmed
/// and without duplicates, as a set; UTM parameters and Open Graph metadata by value; times as
/// instants; routing rules by <see cref="RuleEquality.Same"/>. The member names are the ones the
/// <c>Changed:</c> line shows, in its order.
/// </remarks>
internal static class LinkChangeComparer
{
    /// <summary>The name of the title.</summary>
    public const string Title = "title";

    /// <summary>The name of the description.</summary>
    public const string Description = "description";

    /// <summary>The name of the target URL.</summary>
    public const string TargetUrl = "target URL";

    /// <summary>The name of the deep link path.</summary>
    public const string DeeplinkPath = "deep link path";

    /// <summary>The name of the routing rules.</summary>
    public const string RoutingRules = "routing rules";

    /// <summary>The name of the Open Graph metadata.</summary>
    public const string OpenGraph = "Open Graph";

    /// <summary>The name of the UTM parameters.</summary>
    public const string Utm = "UTM";

    /// <summary>The name of the template.</summary>
    public const string Template = "template";

    /// <summary>The name of the tags.</summary>
    public const string Tags = "tags";

    /// <summary>The name of the start time.</summary>
    public const string Start = "start";

    /// <summary>The name of the expiry.</summary>
    public const string Expiry = "expiry";

    /// <summary>The name of the expired URL.</summary>
    public const string ExpiredUrl = "expired URL";

    /// <summary>The name of the switch.</summary>
    public const string Active = "active";

    /// <summary>The members a <c>PATCH</c> body would change on a link; empty when it would change nothing.</summary>
    /// <param name="request">The body; absent members change nothing.</param>
    /// <param name="link">The link as it is.</param>
    /// <returns>The names of the members whose value would change, in the order of the <c>Changed:</c> line.</returns>
    public static IReadOnlyList<string> Changes(UpdateLinkRequest request, LinkResponse link)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(link);

        List<string> changes = [];
        Add(changes, Title, request.Title.IsGiven && !SameText(request.Title.Value, link.Title));
        Add(changes, Description, request.Description.IsGiven && !SameText(request.Description.Value, link.Description));
        Add(changes, TargetUrl, request.TargetUrl.IsGiven && !SameText(request.TargetUrl.Value, link.TargetUrl));
        Add(changes, DeeplinkPath, request.DeeplinkPath.IsGiven && !SameText(request.DeeplinkPath.Value, link.DeeplinkPath));
        Add(changes, RoutingRules, request.RoutingRules.IsGiven && !RuleEquality.Same(request.RoutingRules.Value ?? [], link.RoutingRules));
        Add(changes, OpenGraph, request.Og.IsGiven && !SameOg(request.Og.Value, link.Og));
        Add(changes, Utm, request.Utm.IsGiven && !SameUtm(request.Utm.Value ?? ReadOnlyDictionary<string, string>.Empty, link.Utm));
        Add(changes, Template, request.CampaignId.Or(link.CampaignId) != link.CampaignId);
        Add(changes, Tags, request.Tags.IsGiven && !SameTags(request.Tags.Value ?? [], link.Tags));
        Add(changes, Start, request.StartsAt.Or(link.StartsAt) != link.StartsAt);
        Add(changes, Expiry, request.ExpiresAt.Or(link.ExpiresAt) != link.ExpiresAt);
        Add(changes, ExpiredUrl, request.ExpiredUrl.IsGiven && !SameText(request.ExpiredUrl.Value, link.ExpiredUrl));
        Add(changes, Active, request.IsActive.Or(link.IsActive) != link.IsActive);
        return changes;
    }

    /// <summary>The members that differ between two states of a link, for example before and after a write.</summary>
    /// <param name="before">The earlier state.</param>
    /// <param name="after">The later state.</param>
    /// <returns>The names of the members whose value differs, in the order of the <c>Changed:</c> line.</returns>
    public static IReadOnlyList<string> Changes(LinkResponse before, LinkResponse after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        List<string> changes = [];
        Add(changes, Title, !SameText(before.Title, after.Title));
        Add(changes, Description, !SameText(before.Description, after.Description));
        Add(changes, TargetUrl, !SameText(before.TargetUrl, after.TargetUrl));
        Add(changes, DeeplinkPath, !SameText(before.DeeplinkPath, after.DeeplinkPath));
        Add(changes, RoutingRules, !RuleEquality.Same(before.RoutingRules, after.RoutingRules));
        Add(changes, OpenGraph, !SameOg(before.Og, after.Og));
        Add(changes, Utm, !SameUtm(before.Utm, after.Utm));
        Add(changes, Template, before.CampaignId != after.CampaignId);
        Add(changes, Tags, !SameTags(before.Tags, after.Tags));
        Add(changes, Start, before.StartsAt != after.StartsAt);
        Add(changes, Expiry, before.ExpiresAt != after.ExpiresAt);
        Add(changes, ExpiredUrl, !SameText(before.ExpiredUrl, after.ExpiredUrl));
        Add(changes, Active, before.IsActive != after.IsActive);
        return changes;
    }

    /// <summary>Adds a member name when its value changed.</summary>
    /// <param name="changes">The names so far.</param>
    /// <param name="name">The member name.</param>
    /// <param name="changed">Whether the value changed.</param>
    private static void Add(List<string> changes, string name, bool changed)
    {
        if (changed)
        {
            changes.Add(name);
        }
    }

    /// <summary>Whether two texts are the same after trimming, an empty text counting as absent.</summary>
    /// <param name="left">One text.</param>
    /// <param name="right">The other text.</param>
    /// <returns><see langword="true"/> for the same text.</returns>
    private static bool SameText(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);

    /// <summary>A text trimmed, or <see langword="null"/> when it is empty.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The trimmed text, or <see langword="null"/>.</returns>
    private static string? Normalize(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>Whether two sets of Open Graph metadata have the same fields; no metadata equals metadata without fields.</summary>
    /// <param name="left">One set, or <see langword="null"/>.</param>
    /// <param name="right">The other set, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> for the same fields.</returns>
    private static bool SameOg(OgMeta? left, OgMeta? right) =>
        SameText(left?.Title, right?.Title)
        && SameText(left?.Description, right?.Description)
        && SameText(left?.ImageUrl, right?.ImageUrl)
        && SameText(left?.SiteName, right?.SiteName)
        && SameText(left?.Type, right?.Type)
        && SameText(left?.TwitterCard, right?.TwitterCard);

    /// <summary>Whether two sets of UTM parameters hold the same keys with the same values.</summary>
    /// <param name="left">One set.</param>
    /// <param name="right">The other set.</param>
    /// <returns><see langword="true"/> for the same parameters.</returns>
    private static bool SameUtm(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, string> pair in left)
        {
            if (!right.TryGetValue(pair.Key, out string? value) || !string.Equals(pair.Value, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether two tag lists hold the same tags the way the server stores them, in any order.</summary>
    /// <param name="left">One list.</param>
    /// <param name="right">The other list.</param>
    /// <returns><see langword="true"/> for the same tags.</returns>
    private static bool SameTags(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        TagSet(left).SetEquals(TagSet(right));

    /// <summary>The tags as the server stores them: trimmed, lower case, without empty ones and duplicates.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The set.</returns>
    private static HashSet<string> TagSet(IReadOnlyList<string> tags) =>
        new(tags.Select(LinkOptionParsers.NormalizeTag).Where(tag => tag.Length > 0), StringComparer.Ordinal);
}
