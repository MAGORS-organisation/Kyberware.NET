namespace Kyberware.Domain.Routing;

/// <summary>One routing rule. The first rule that matches decides.</summary>
public sealed record RoutingRule
{
    /// <summary>The identifier of the rule, unique in the short link. The simulation names a rule with it.</summary>
    public required string Id { get; init; }

    /// <summary>
    /// The conditions of the rule. <c>null</c> is the default rule, which matches each client. A list of rules needs
    /// one default rule, and it must be the last one.
    /// </summary>
    public RuleCondition? When { get; init; }

    /// <summary>What happens when the rule matches.</summary>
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
