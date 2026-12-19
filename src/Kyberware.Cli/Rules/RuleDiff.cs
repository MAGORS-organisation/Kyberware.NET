using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Describes what changed between two rule sets, rule by rule, for the lines printed after the
/// rules were saved.
/// </summary>
internal static class RuleDiff
{
    /// <summary>The line for rules whose shared ids now come in another order.</summary>
    public const string OrderChanged = "Changed the order of the rules.";

    /// <summary>Describes the changes, matching rules by id.</summary>
    /// <param name="before">The rules before.</param>
    /// <param name="after">The rules after.</param>
    /// <returns>
    /// <c>Added rule "&lt;id&gt;".</c> and <c>Changed rule "&lt;id&gt;".</c> in the new order, then
    /// <c>Removed rule "&lt;id&gt;".</c> in the old order, then <see cref="OrderChanged"/> when the
    /// ids both sets share are in another order; empty when nothing changed.
    /// </returns>
    public static IReadOnlyList<string> Describe(IReadOnlyList<RoutingRule> before, IReadOnlyList<RoutingRule> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        Dictionary<string, RoutingRule> beforeById = new(StringComparer.Ordinal);
        List<string> beforeOrder = [];
        foreach (RoutingRule rule in before)
        {
            if (beforeById.TryAdd(rule.Id ?? string.Empty, rule))
            {
                beforeOrder.Add(rule.Id ?? string.Empty);
            }
        }

        HashSet<string> afterIds = new(StringComparer.Ordinal);
        List<string> afterOrder = [];
        List<string> lines = [];
        foreach (RoutingRule rule in after)
        {
            string id = rule.Id ?? string.Empty;
            if (!afterIds.Add(id))
            {
                continue;
            }

            afterOrder.Add(id);
            if (!beforeById.TryGetValue(id, out RoutingRule? previous))
            {
                lines.Add("Added rule \"" + id + "\".");
            }
            else if (!RuleEquality.SameRule(previous, rule))
            {
                lines.Add("Changed rule \"" + id + "\".");
            }
        }

        foreach (string id in beforeOrder)
        {
            if (!afterIds.Contains(id))
            {
                lines.Add("Removed rule \"" + id + "\".");
            }
        }

        IEnumerable<string> sharedBefore = beforeOrder.Where(afterIds.Contains);
        IEnumerable<string> sharedAfter = afterOrder.Where(beforeById.ContainsKey);
        if (!sharedBefore.SequenceEqual(sharedAfter, StringComparer.Ordinal))
        {
            lines.Add(OrderChanged);
        }

        return lines;
    }
}
