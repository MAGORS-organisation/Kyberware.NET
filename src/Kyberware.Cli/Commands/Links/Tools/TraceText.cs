using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The words with which the table of <c>kyberware links test</c> shows a step of a simulation. The other formats have the
/// values of the API.
/// </summary>
/// <remarks>
/// A newer server can send a result or a reason that this CLI client does not know. The table then shows the value itself.
/// </remarks>
internal static class TraceText
{
    /// <summary>What the table says in place of the trace of a link without rules.</summary>
    public const string NoRules = "This link has no routing rules, so it answers 404.";

    /// <summary>The text of the result column: a symbol and its words.</summary>
    /// <param name="step">The step.</param>
    /// <returns><c>✓ matched</c>, <c>✗ not matched</c> or <c>· not evaluated</c>.</returns>
    public static string Result(SimulationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);

        return step.Result switch
        {
            SimulationResults.Matched => StatusSymbols.Success + " matched",
            SimulationResults.NotMatched => StatusSymbols.Error + " not matched",
            SimulationResults.NotEvaluated => StatusSymbols.Info + " not evaluated",
            _ => step.Result,
        };
    }

    /// <summary>The text of the reason column: the sentence of the server, or one for a reason without a sentence.</summary>
    /// <param name="step">The step.</param>
    /// <returns>For example <c>The client is android and the rule requires ios.</c></returns>
    public static string Reason(SimulationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);

        return step.Detail ?? step.Reason switch
        {
            SimulationReasons.ConditionsMet => "Each condition holds.",
            SimulationReasons.DefaultRule => "The default rule matches each client.",
            SimulationReasons.NoAction => "The rule has no action.",
            SimulationReasons.EarlierRuleMatched => "An earlier rule matched.",
            _ => step.Reason,
        };
    }
}
