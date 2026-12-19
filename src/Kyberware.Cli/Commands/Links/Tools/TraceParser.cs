using System.Globalization;
using System.Text.RegularExpressions;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Reads the trace of <c>POST /api/v1/links/{id}/simulate</c>, whose sentences the server writes from
/// fixed templates (<c>SimulationStrings.cs</c>), into one row per rule.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>Rule n "id" matched: reason.</c> is a match with the reason.</item>
/// <item><c>Rule n "id" is the default rule, so it matches every client.</c> is a match by the default rule.</item>
/// <item><c>Rule n "id" did not match: reason.</c> is a rule that lost, with the reason.</item>
/// <item><c>Rule n "id" was not evaluated because rule m had already matched.</c> is a skipped rule.</item>
/// <item><c>A/B variant "v" was selected for bucket b.</c> is added to the reason of the row before it.</item>
/// <item>Any other sentence is a note, kept as it is.</item>
/// </list>
/// </remarks>
internal static partial class TraceParser
{
    /// <summary>The reason of a row that the default rule matched.</summary>
    public const string DefaultRuleReason = "the default rule";

    /// <summary>Reads a trace.</summary>
    /// <param name="trace">The sentences, in the server's order.</param>
    /// <returns>The rows, in the same order; an A/B sentence adds no row of its own.</returns>
    public static IReadOnlyList<TraceRow> Parse(IReadOnlyList<string> trace)
    {
        ArgumentNullException.ThrowIfNull(trace);

        List<TraceRow> rows = [];
        foreach (string? sentence in trace)
        {
            string line = sentence ?? string.Empty;

            Match match = MatchedPattern().Match(line);
            if (match.Success && Number(match.Groups[1]) is int matched)
            {
                rows.Add(new TraceRow(matched, match.Groups[2].Value, TraceRow.Matched, match.Groups[3].Value));
                continue;
            }

            match = DefaultPattern().Match(line);
            if (match.Success && Number(match.Groups[1]) is int byDefault)
            {
                rows.Add(new TraceRow(byDefault, match.Groups[2].Value, TraceRow.Matched, DefaultRuleReason));
                continue;
            }

            match = NotMatchedPattern().Match(line);
            if (match.Success && Number(match.Groups[1]) is int lost)
            {
                rows.Add(new TraceRow(lost, match.Groups[2].Value, TraceRow.NoMatch, match.Groups[3].Value));
                continue;
            }

            match = SkippedPattern().Match(line);
            if (match.Success && Number(match.Groups[1]) is int skipped)
            {
                rows.Add(new TraceRow(skipped, match.Groups[2].Value, TraceRow.Skipped, "rule " + match.Groups[3].Value + " had already matched"));
                continue;
            }

            match = VariantPattern().Match(line);
            if (match.Success && rows.Count > 0)
            {
                TraceRow previous = rows[^1];
                rows[^1] = previous with
                {
                    Reason = previous.Reason + "; A/B variant " + match.Groups[1].Value + " (bucket " + match.Groups[2].Value + ")",
                };
                continue;
            }

            rows.Add(new TraceRow(null, null, TraceRow.Note, line));
        }

        return rows;
    }

    /// <summary>Reads a rule number.</summary>
    /// <param name="group">The group that holds the digits.</param>
    /// <returns>The number, or <see langword="null"/> when it does not fit an <see cref="int"/>.</returns>
    private static int? Number(Group group) =>
        int.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;

    /// <summary><c>Rule n "id" matched: reason.</c></summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^Rule ([0-9]+) \"(.*)\" matched: (.*)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MatchedPattern();

    /// <summary><c>Rule n "id" is the default rule, so it matches every client.</c></summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^Rule ([0-9]+) \"(.*)\" is the default rule, so it matches every client\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex DefaultPattern();

    /// <summary><c>Rule n "id" did not match: reason.</c></summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^Rule ([0-9]+) \"(.*)\" did not match: (.*)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex NotMatchedPattern();

    /// <summary><c>Rule n "id" was not evaluated because rule m had already matched.</c></summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^Rule ([0-9]+) \"(.*)\" was not evaluated because rule ([0-9]+) had already matched\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex SkippedPattern();

    /// <summary><c>A/B variant "v" was selected for bucket b.</c></summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^A/B variant \"(.*)\" was selected for bucket ([0-9]+)\\.$", RegexOptions.CultureInvariant)]
    private static partial Regex VariantPattern();
}
