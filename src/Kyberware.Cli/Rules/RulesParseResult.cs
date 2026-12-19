using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// What <see cref="RulesYaml.Read(string)"/> found in a rules document.
/// </summary>
/// <param name="Rules">
/// The rules when the document could be read without problems (an empty list for an empty
/// document), or <see langword="null"/> when <paramref name="Problems"/> is not empty.
/// </param>
/// <param name="Problems">
/// The syntax and shape problems, in file order; empty when the document could be read. The rules
/// themselves are checked afterwards by <see cref="RulesValidator"/>.
/// </param>
/// <param name="SourceMap">Where each rule, field and list item is in the text.</param>
/// <param name="IsEmpty">
/// Whether the text holds no YAML content: nothing, only comments, or a null document.
/// </param>
internal sealed record RulesParseResult(
    IReadOnlyList<RoutingRule>? Rules,
    IReadOnlyList<RuleProblem> Problems,
    RulesSourceMap SourceMap,
    bool IsEmpty);
