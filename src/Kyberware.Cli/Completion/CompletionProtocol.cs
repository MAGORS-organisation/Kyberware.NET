using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Cli.Output;

namespace Kyberware.Cli.Completion;

/// <summary>
/// The answer the <c>[complete:v1]</c> directive writes for the completion scripts, and the rules that keep it safe for
/// every shell: whitelisted ASCII candidates and short ASCII descriptions.
/// </summary>
/// <remarks>
/// <para>
/// The answer is one line per candidate, <c>value</c> or <c>value&lt;TAB&gt;description</c>, in the engine's order; or
/// the single line <see cref="FilesLine"/> when the engine has no candidate and the value being completed is a file path;
/// or nothing at all. Every line ends in <c>\n</c>. A line starting with <c>:</c> is a directive to the script, and
/// scripts ignore every <c>:</c> line they do not know.
/// </para>
/// <para>
/// Nothing but safe text is ever written, so no script has to quote a candidate for its shell, no value can be mistaken
/// for a <c>:</c> line, and Windows PowerShell 5.1 decodes the answer whatever its console code page.
/// </para>
/// </remarks>
internal static partial class CompletionProtocol
{
    /// <summary>The line that tells a script to let the shell complete file names.</summary>
    public const string FilesLine = ":files";

    /// <summary>The longest description; a longer one is cut with <c>...</c>.</summary>
    public const int MaxDescriptionLength = 80;

    /// <summary>How many characters of a long description are kept before it is cut back to a space.</summary>
    private const int CutLength = MaxDescriptionLength - 3;

    /// <summary>A long description is cut back to its last space only when that space comes after this index.</summary>
    private const int MinimumCutIndex = 40;

    /// <summary>Formats an answer: one line per candidate, or the files line, or nothing.</summary>
    /// <param name="answer">The answer of the engine.</param>
    /// <returns>The text to write to standard output, with <c>\n</c> line endings.</returns>
    public static string Format(CompletionAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        StringBuilder text = new();
        foreach (CompletionCandidate candidate in answer.Candidates)
        {
            text.Append(candidate.Value);
            if (!string.IsNullOrEmpty(candidate.Description))
            {
                text.Append('\t').Append(candidate.Description);
            }

            text.Append('\n');
        }

        if (answer.Candidates.Count == 0 && answer.Files)
        {
            text.Append(FilesLine).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// Whether a value may be offered: <c>^[A-Za-z0-9_][A-Za-z0-9_.:/-]{0,199}$</c>, the whole text, for example
    /// <c>links:read</c>, <c>aggregate_only</c> or <c>https://kyberware.example.com</c>.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when it is safe in every shell.</returns>
    public static bool IsSafeValue(string? value) => value is not null && SafeValue().IsMatch(value);

    /// <summary>Whether a subcommand may be offered: <c>^[a-z0-9][a-z0-9-]{0,63}$</c>, the whole name.</summary>
    /// <param name="name">The command name.</param>
    /// <returns><see langword="true"/> when it is safe in every shell.</returns>
    public static bool IsSafeCommandName(string? name) => name is not null && SafeCommandName().IsMatch(name);

    /// <summary>Whether an option may be offered: <c>^--[a-z0-9][a-z0-9-]{0,63}$</c>, the whole name.</summary>
    /// <param name="name">The option name.</param>
    /// <returns><see langword="true"/> when it is safe in every shell.</returns>
    public static bool IsSafeOptionName(string? name) => name is not null && SafeOptionName().IsMatch(name);

    /// <summary>
    /// The menu text of a help text: backticks removed, every character made visible
    /// (<see cref="TerminalText.Reveal(string)"/>), white-space runs collapsed to one space and trimmed, the first sentence
    /// (the text before the first <c>". "</c>, else without one final period), every character outside U+0020 to U+007E
    /// replaced with <c>?</c>, and a text longer than 80 characters cut to its first 77, back to their last space when
    /// that space is after index 40, plus <c>...</c>.
    /// </summary>
    /// <param name="text">The help text, or <see langword="null"/>.</param>
    /// <returns>The description, or <see langword="null"/> when there is none.</returns>
    /// <example><c>The profile to use. Default: KYBERWARE_PROFILE, then the current profile.</c> → <c>The profile to use</c>.</example>
    public static string? Describe(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string visible = TerminalText.Reveal(text.Replace("`", string.Empty, StringComparison.Ordinal));
        string collapsed = WhiteSpace().Replace(visible, " ").Trim();

        int end = collapsed.IndexOf(". ", StringComparison.Ordinal);
        string sentence = end >= 0
            ? collapsed[..end]
            : collapsed.EndsWith('.', StringComparison.Ordinal) ? collapsed[..^1] : collapsed;

        StringBuilder ascii = new(sentence.Length);
        foreach (char c in sentence)
        {
            ascii.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        string description = ascii.ToString().Trim();
        if (description.Length > MaxDescriptionLength)
        {
            string head = description[..CutLength];
            int space = head.LastIndexOf(' ', StringComparison.Ordinal);
            if (space > MinimumCutIndex)
            {
                head = head[..space];
            }

            description = head.Trim() + "...";
        }

        return description.Length == 0 ? null : description;
    }

    /// <summary>A safe value; <c>\z</c>, so a final line break never passes.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.:/-]{0,199}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeValue();

    /// <summary>A safe command name; <c>\z</c>, so a final line break never passes.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeCommandName();

    /// <summary>A safe option name; <c>\z</c>, so a final line break never passes.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"^--[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeOptionName();

    /// <summary>A run of white space.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteSpace();
}
