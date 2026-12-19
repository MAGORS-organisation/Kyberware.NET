using System.Globalization;
using System.Text;
using Kyberware.Cli.Output;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Turns a <see cref="RuleProblem"/> into the line the user reads (§3.3):
/// <c>Rule 2 "android-sk" · when.country[0] (line 14): "CZE" is not a two-letter …</c>.
/// </summary>
/// <remarks>
/// Every line passes through <see cref="TerminalText.Sanitize(string)"/>, because rule ids and
/// values come from the user and may hold line breaks or escape sequences.
/// </remarks>
internal static class RuleProblemFormatter
{
    /// <summary>The start of every path inside one rule.</summary>
    private const string RulePrefix = "rules[";

    /// <summary>Formats one problem.</summary>
    /// <param name="problem">The problem.</param>
    /// <param name="rules">The rules the problem is about, for the rule ids; <see langword="null"/> when they could not be read.</param>
    /// <param name="lineOffset">Added to the line number, for a file whose header changed since it was read.</param>
    /// <returns>
    /// <c>Rule &lt;n&gt; "&lt;id&gt;" · &lt;rest of path&gt; (line &lt;L&gt;): &lt;message&gt;</c>;
    /// <c>Rule &lt;n&gt; "&lt;id&gt;" (line &lt;L&gt;): …</c> for the rule itself; <c>Rule &lt;n&gt;</c>
    /// when the id is blank or unknown; <c>Rules (line &lt;L&gt;): …</c> for the whole list; the path
    /// as it is for any other path. The line part is left out when the line is unknown.
    /// </returns>
    public static string Format(RuleProblem problem, IReadOnlyList<RoutingRule>? rules, int lineOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(problem);

        StringBuilder builder = new();
        builder.Append(Location(problem.Path, rules));
        if (problem.Line is int line)
        {
            builder.Append(" (line ").Append((line + lineOffset).ToString(CultureInfo.InvariantCulture)).Append(')');
        }

        builder.Append(": ").Append(problem.Message);
        return TerminalText.Sanitize(builder.ToString());
    }

    /// <summary>
    /// Sorts problems by rule (problems about the whole list first, other paths last), then by
    /// position in the file, keeping the original order among equals.
    /// </summary>
    /// <param name="problems">The problems.</param>
    /// <returns>The sorted problems.</returns>
    public static IReadOnlyList<RuleProblem> Sort(IEnumerable<RuleProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);

        return problems
            .Select((problem, index) => (Problem: problem, Index: index))
            .OrderBy(entry => RuleIndex(entry.Problem.Path))
            .ThenBy(entry => entry.Problem.Line ?? int.MaxValue)
            .ThenBy(entry => entry.Problem.Column ?? int.MaxValue)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Problem)
            .ToList();
    }

    /// <summary>Splits a path of the form <c>rules[i]…</c> into the rule index and the rest.</summary>
    /// <param name="path">The path.</param>
    /// <param name="index">The 0-based rule index.</param>
    /// <param name="rest">The rest of the path without the leading dot, for example <c>then.url</c>; empty for the rule itself.</param>
    /// <returns><see langword="true"/> when the path is inside one rule.</returns>
    public static bool TrySplitRulePath(string path, out int index, out string rest)
    {
        ArgumentNullException.ThrowIfNull(path);

        index = -1;
        rest = string.Empty;
        if (!path.StartsWith(RulePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        int close = path.IndexOf(']', RulePrefix.Length, StringComparison.Ordinal);
        if (close < 0
            || !int.TryParse(
                path.AsSpan(RulePrefix.Length, close - RulePrefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out index))
        {
            index = -1;
            return false;
        }

        rest = path[(close + 1)..];
        if (rest.StartsWith('.', StringComparison.Ordinal))
        {
            rest = rest[1..];
        }

        return true;
    }

    /// <summary>The location part of a formatted problem.</summary>
    /// <param name="path">The path.</param>
    /// <param name="rules">The rules, or <see langword="null"/>.</param>
    /// <returns>The location.</returns>
    private static string Location(string path, IReadOnlyList<RoutingRule>? rules)
    {
        if (path.Length == 0 || string.Equals(path, RulesSchema.RulesKey, StringComparison.Ordinal))
        {
            return "Rules";
        }

        if (!TrySplitRulePath(path, out int index, out string rest))
        {
            return path;
        }

        StringBuilder builder = new();
        builder.Append("Rule ").Append((index + 1).ToString(CultureInfo.InvariantCulture));
        string? id = rules is not null && index < rules.Count ? rules[index]?.Id : null;
        if (!string.IsNullOrWhiteSpace(id))
        {
            builder.Append(" \"").Append(id).Append('"');
        }

        if (rest.Length > 0)
        {
            builder.Append(" · ").Append(rest);
        }

        return builder.ToString();
    }

    /// <summary>The sort key of a path: -1 for the whole list, the rule index, or last for other paths.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The key.</returns>
    private static int RuleIndex(string path)
    {
        if (string.Equals(path, RulesSchema.RulesKey, StringComparison.Ordinal))
        {
            return -1;
        }

        return TrySplitRulePath(path, out int index, out _) ? index : int.MaxValue;
    }
}
