using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// The rules of a <c>--rules-file</c> that passed every blocking check, with the advice to print.
/// </summary>
/// <param name="Rules">The rules; empty only when the caller allowed an empty list.</param>
/// <param name="Advice">
/// Non-blocking hints (<see cref="RuleProblemSource.Advice"/>), to print as warnings with
/// <see cref="RuleProblemFormatter.Format"/>.
/// </param>
internal sealed record RulesFileResult(IReadOnlyList<RoutingRule> Rules, IReadOnlyList<RuleProblem> Advice);
