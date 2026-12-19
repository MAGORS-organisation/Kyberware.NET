using System.Globalization;
using System.Text;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// How the abuse commands show reports: the excerpt of the reporter's text in a table, the link and the
/// workspace of a report, counts, the truncation warnings of the lists, and the CSV form of the reporter's and
/// the operator's texts, which the CSV writer keeps spreadsheets from evaluating.
/// </summary>
/// <remarks>
/// The reporter's text comes from an anonymous public form, so a table shows only a short excerpt of it with
/// every invisible or control character marked; JSON and YAML carry the whole texts exactly as stored.
/// </remarks>
internal static class AbuseDisplay
{
    /// <summary>The most text elements an excerpt keeps.</summary>
    public const int ExcerptLength = 40;

    /// <summary>What an excerpt ends with when it was cut or more lines follow.</summary>
    private const string Ellipsis = "…";

    /// <summary>
    /// The excerpt of a reporter's text for a table: its first non-blank line with every run of white space
    /// collapsed to one space, made visible with <see cref="TerminalText.Reveal"/>, at most
    /// <see cref="ExcerptLength"/> text elements (a character with its combining marks, or an emoji, is never
    /// split); <c>…</c> follows when the line was cut or more lines follow.
    /// </summary>
    /// <param name="text">The reporter's text, or <see langword="null"/>.</param>
    /// <returns>The excerpt, or <see langword="null"/> (an absent value) when the text is absent or blank.</returns>
    public static string? Excerpt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] lines = TerminalText.SplitLines(text);
        int first = Array.FindIndex(lines, candidate => !string.IsNullOrWhiteSpace(candidate));
        if (first < 0)
        {
            return null;
        }

        bool more = lines.Skip(first + 1).Any(candidate => !string.IsNullOrWhiteSpace(candidate));
        string excerpt = TerminalText.Reveal(CollapseWhiteSpace(lines[first]));

        StringInfo elements = new(excerpt);
        if (elements.LengthInTextElements > ExcerptLength)
        {
            return elements.SubstringByTextElements(0, ExcerptLength).TrimEnd() + Ellipsis;
        }

        return more ? excerpt + Ellipsis : excerpt;
    }

    /// <summary>A number of reports: <c>1 report</c>, <c>1,204 reports</c>.</summary>
    /// <param name="count">The number.</param>
    /// <returns>The text.</returns>
    public static string ReportCount(int count) =>
        count == 1 ? "1 report" : DisplayFormat.Count(count) + " reports";

    /// <summary>
    /// The link of a report in the table of <c>kyberware abuse reports</c>: its short link, with
    /// <c> (quarantined)</c> when it is quarantined, when the link was looked up; its id otherwise.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <param name="links">The links that were looked up, by link id.</param>
    /// <returns>The text, made visible.</returns>
    public static string Link(AbuseReportDetailResponse report, IReadOnlyDictionary<string, LinkResponse> links)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(links);

        string id = report.LinkId ?? string.Empty;
        if (links.TryGetValue(id, out LinkResponse? link) && link is not null)
        {
            string shown = TerminalText.Reveal(LinkDisplay.ShortLink(link));
            return link.QuarantinedAt is null ? shown : shown + " (quarantined)";
        }

        return TerminalText.Reveal(id);
    }

    /// <summary>A workspace in the abuse queue: its slug when the workspace list was read and holds it, else its short id.</summary>
    /// <param name="workspaceId">The workspace id.</param>
    /// <param name="slugs">The slugs by workspace id, or <see langword="null"/> when the list could not be read.</param>
    /// <returns>The slug, made visible, or the short id.</returns>
    public static string Workspace(Guid workspaceId, IReadOnlyDictionary<Guid, string>? slugs) =>
        slugs is not null && slugs.TryGetValue(workspaceId, out string? slug) && !string.IsNullOrWhiteSpace(slug)
            ? TerminalText.Reveal(slug)
            : ShortId.Of(workspaceId);

    /// <summary>
    /// The warnings after a list, one per status whose answer was full, in the order the statuses were read:
    /// newer reports of that status may be missing.
    /// </summary>
    /// <param name="read">What the list read.</param>
    /// <returns>The warnings; none when no status was full.</returns>
    public static IReadOnlyList<string> TruncationWarnings(ReportRead read)
    {
        ArgumentNullException.ThrowIfNull(read);

        string limit = DisplayFormat.Count(read.Limit);
        return
        [
            .. read.FullStatuses.Select(status => read.Limit >= AbuseApi.MaxLimit
                ? "Only the oldest " + limit + " " + status
                    + " reports are shown: the server lists reports oldest first and cannot page further, so newer ones may be missing."
                : "Only the oldest " + limit + " " + status
                    + " reports are shown, so newer ones may be missing. Add a larger --limit, at most 200, to see more."),
        ];
    }

    /// <summary>
    /// The CSV form of a reporter's text or an operator's note, so a terminal gets no control character: CR LF and a
    /// lone CR become LF; a tab becomes a space; every other character <see cref="TerminalText.IsUnsafe"/> marks, LF
    /// excepted, becomes U+FFFD. The CSV writer then neutralizes it against spreadsheet formulas, as every CSV cell
    /// (<see cref="CsvWriter.NeutralizeCell"/>).
    /// </summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns>The CSV value; <see langword="null"/> and an empty text stay as they are.</returns>
    public static string? CsvText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        StringBuilder builder = new(lines.Length);
        foreach (char c in lines)
        {
            builder.Append(c switch
            {
                '\n' => '\n',
                '\t' => ' ',
                _ when TerminalText.IsUnsafe(c) => TerminalText.Replacement,
                _ => c,
            });
        }

        return builder.ToString();
    }

    /// <summary>Joins words with <c>, </c> and <c> and </c> before the last: <c>new and triaged</c>, <c>new, triaged and resolved</c>.</summary>
    /// <param name="words">The words, at least one.</param>
    /// <returns>The phrase.</returns>
    internal static string JoinWithAnd(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);

        return words.Count switch
        {
            0 => string.Empty,
            1 => words[0],
            _ => string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1],
        };
    }

    /// <summary>Replaces every run of white space with one space and trims the ends.</summary>
    /// <param name="line">One line of text.</param>
    /// <returns>The collapsed line.</returns>
    private static string CollapseWhiteSpace(string line)
    {
        StringBuilder builder = new(line.Length);
        bool space = false;
        foreach (char c in line.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
