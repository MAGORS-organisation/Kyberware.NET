using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// The routing-rules document the CLI reads and writes: <c>{"rules": [...]}</c> with the API's wire
/// names, the same in YAML and in JSON.
/// </summary>
internal sealed record RulesDocument
{
    /// <summary>The rules, checked from the first to the last; the last one is the default rule.</summary>
    public required IReadOnlyList<RoutingRule> Rules { get; init; }
}
