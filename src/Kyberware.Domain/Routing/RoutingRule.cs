namespace Kyberware.Domain.Routing;

/// <summary>
/// One routing rule. Rules are data, never code: they are evaluated deterministically,
/// in order, and the first match wins.
/// </summary>
public sealed record RoutingRule
{
    /// <summary>
    /// Stable identifier of the rule, unique within the link. The simulator names the rule that matched by it
    /// (<c>matched_rule_id</c>), and the CLI client addresses a rule by it. A click event does not store it.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The match condition. <see langword="null"/> marks the default rule, which matches every client.
    /// A rule set must contain exactly one such rule and it must be the last one; a set without it
    /// cannot be saved.
    /// </summary>
    public RuleCondition? When { get; init; }

    /// <summary>What to do once the rule matches.</summary>
    public required RuleAction Then { get; init; }

    /// <summary>Whether this is a default rule that sends each client to a target, so that a new target must change it too.</summary>
    /// <param name="target">The web fallback target of the link or the campaign, without white space at its ends.</param>
    /// <returns><see langword="false"/> for a rule whose author sent the default case somewhere else.</returns>
    /// <remarks>
    /// The edge node reads only the rules. If this rule stayed at the old target, the link would show the new one and send each
    /// visitor to the old one.
    /// </remarks>
    public bool FollowsTarget(string target) =>
        When is null
        && Then is { Action: RoutingActionKind.Web, Url: { } url }
        && string.Equals(url.Trim(), target, StringComparison.Ordinal);
}
