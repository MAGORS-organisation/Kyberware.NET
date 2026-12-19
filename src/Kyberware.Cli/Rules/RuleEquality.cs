using System.Text.Json;
using System.Text.Json.Nodes;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Compares rules the way the server stores them: as their JSON in the wire format. Two rule sets
/// are the same when sending either would store the same document.
/// </summary>
internal static class RuleEquality
{
    /// <summary>Whether two rule sets serialize to the same JSON, order included.</summary>
    /// <param name="left">One rule set.</param>
    /// <param name="right">The other rule set.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    public static bool Same(IReadOnlyList<RoutingRule> left, IReadOnlyList<RoutingRule> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(left, KyberwareJson.Default),
            JsonSerializer.SerializeToNode(right, KyberwareJson.Default));
    }

    /// <summary>Whether two rules serialize to the same JSON.</summary>
    /// <param name="left">One rule.</param>
    /// <param name="right">The other rule.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    public static bool SameRule(RoutingRule left, RoutingRule right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(left, KyberwareJson.Default),
            JsonSerializer.SerializeToNode(right, KyberwareJson.Default));
    }
}
