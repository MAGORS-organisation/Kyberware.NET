using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Reads the server's refusal of a rule set (§3.3), so that the rules editor can show it like a
/// local problem and reopen the file.
/// </summary>
/// <remarks>
/// The server names rule problems in the <c>errors</c> member under <c>routing_rules[i]…</c>, the
/// paths of <see cref="Kyberware.Domain.Routing.RoutingRuleValidator"/> with a <c>routing_</c>
/// prefix. Whenever rules are sent, the server also re-checks the stored <c>target_url</c> and
/// <c>expired_url</c>; such a refusal is not something the rules editor can fix, so it is not a rule
/// problem, and <see cref="TargetHint(KyberwareApiException, string)"/> says what to do instead.
/// </remarks>
internal static class ServerRuleErrors
{
    /// <summary>The <c>errors</c> key of the rule set and the start of every key inside it.</summary>
    private const string RulesErrorKey = "routing_rules";

    /// <summary>The prefix the server adds to the validator's paths.</summary>
    private const string RoutingPrefix = "routing_";

    /// <summary>The message when the server gave neither field errors nor a detail.</summary>
    private const string FallbackMessage = "The server refused the rules.";

    /// <summary>Turns the server's answer into rule problems.</summary>
    /// <param name="problem">The problem document of the answer.</param>
    /// <param name="map">Where the rules are in the file that was sent, or <see langword="null"/>.</param>
    /// <returns>
    /// One <see cref="RuleProblemSource.Server"/> problem per field error, with <c>routing_rules…</c>
    /// read as <c>rules…</c>; without field errors one problem at <c>rules</c> with the detail (or
    /// the title). Sorted like local problems.
    /// </returns>
    public static IReadOnlyList<RuleProblem> FromProblem(ApiProblem problem, RulesSourceMap? map)
    {
        ArgumentNullException.ThrowIfNull(problem);

        List<RuleProblem> problems = [];
        foreach (KeyValuePair<string, IReadOnlyList<string>> error in problem.Errors)
        {
            string path = error.Key.StartsWith(RulesErrorKey, StringComparison.Ordinal)
                ? error.Key[RoutingPrefix.Length..]
                : error.Key;
            foreach (string message in error.Value)
            {
                problems.Add(RulesValidator.At(map, path, message, RuleProblemSource.Server));
            }
        }

        if (problems.Count == 0)
        {
            string message = !string.IsNullOrWhiteSpace(problem.Detail)
                ? problem.Detail
                : !string.IsNullOrWhiteSpace(problem.Title) ? problem.Title : FallbackMessage;
            problems.Add(RulesValidator.At(map, RulesSchema.RulesKey, message, RuleProblemSource.Server));
        }

        return RuleProblemFormatter.Sort(problems);
    }

    /// <summary>
    /// Whether a refusal is about the rules themselves, so that the user can fix it in the rules
    /// file: a 400 or 422 answer with an <c>errors</c> key that starts with <c>routing_rules</c>, or
    /// without <c>errors</c> and of type <c>missing-default-rule</c>, <c>invalid-routing-rules</c> or
    /// <c>link-too-large</c>.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    /// <returns><see langword="true"/> for a rule problem.</returns>
    public static bool IsRuleProblem(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.StatusCode is not (400 or 422) || exception.Problem is not { } problem)
        {
            return false;
        }

        if (problem.Errors.Count > 0)
        {
            return problem.Errors.Keys.Any(key => key.StartsWith(RulesErrorKey, StringComparison.Ordinal));
        }

        return problem.Type is ProblemCodes.MissingDefaultRule or ProblemCodes.InvalidRoutingRules or ProblemCodes.LinkTooLarge;
    }

    /// <summary>
    /// The hint for a refusal of the link's stored target or expired URL, which the server re-checks
    /// whenever rules are sent.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    /// <param name="reference">How the user names the link in a command, for example <c>autumn</c>.</param>
    /// <returns>
    /// <c>The link's stored target URL no longer passes the safety check. Change it with `kyberware
    /// links edit &lt;ref&gt; --target-url &lt;url&gt;`.</c> (or the expired URL), or
    /// <see langword="null"/> for any other refusal.
    /// </returns>
    public static string? TargetHint(KyberwareApiException exception, string reference)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(reference);

        if (exception.Problem is not { Type: ProblemCodes.UnsafeTarget } problem)
        {
            return null;
        }

        if (problem.Errors.ContainsKey("target_url"))
        {
            return "The link's stored target URL no longer passes the safety check. Change it with `kyberware links edit "
                + reference + " --target-url <url>`.";
        }

        if (problem.Errors.ContainsKey("expired_url"))
        {
            return "The link's stored expired URL no longer passes the safety check. Change it with `kyberware links edit "
                + reference + " --expired-url <url>`.";
        }

        return null;
    }
}
