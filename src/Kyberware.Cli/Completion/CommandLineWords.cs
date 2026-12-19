using System.Text;

namespace Kyberware.Cli.Completion;

/// <summary>A command line up to the cursor, split into words the way the shells split them.</summary>
/// <param name="Complete">The words before the current one, each ended by white space, quotes removed.</param>
/// <param name="Current">The word at the cursor, quotes removed; empty when the line ends in white space.</param>
/// <param name="CurrentQuoted">Whether the current word contains a quote or a quote is still open in it.</param>
/// <remarks>
/// One rule serves every shell. Only the number of words matters for completion, so a PowerShell path such as
/// <c>C:\temp\x</c>, whose backslashes are read as escapes here (<c>C:tempx</c>), still counts as one word.
/// </remarks>
internal sealed record CommandLineWords(IReadOnlyList<string> Complete, string Current, bool CurrentQuoted)
{
    /// <summary>
    /// Splits a line, read left to right. Outside quotes white space ends the open word, <c>'</c> and <c>"</c> open a
    /// quoted part (and a word) and mark the word quoted, and <c>\</c> adds the next character literally (at the end of
    /// the line it adds itself). Inside <c>'…'</c> every character up to the next <c>'</c> is literal. Inside
    /// <c>"…"</c>, <c>\"</c> adds <c>"</c> and <c>\\</c> adds <c>\</c>; any other character, a lone <c>\</c> included,
    /// is literal, and <c>"</c> closes.
    /// </summary>
    /// <param name="line">The command line from the program word up to the cursor.</param>
    /// <returns>
    /// The words. A word still open at the end of the line (also one with an unterminated quote) is the current word;
    /// otherwise the current word is empty and every word is complete.
    /// </returns>
    public static CommandLineWords Split(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        List<string> complete = [];
        StringBuilder word = new();
        bool inWord = false;
        bool quoted = false;
        char quote = '\0';
        int index = 0;
        while (index < line.Length)
        {
            char c = line[index];
            index++;
            if (quote == '\'')
            {
                if (c == '\'')
                {
                    quote = '\0';
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (quote == '"')
            {
                if (c == '"')
                {
                    quote = '\0';
                }
                else if (c == '\\' && index < line.Length && line[index] is '"' or '\\')
                {
                    word.Append(line[index]);
                    index++;
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    complete.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                    quoted = false;
                }
            }
            else
            {
                inWord = true;
                if (c is '\'' or '"')
                {
                    quote = c;
                    quoted = true;
                }
                else if (c == '\\' && index < line.Length)
                {
                    word.Append(line[index]);
                    index++;
                }
                else
                {
                    word.Append(c);
                }
            }
        }

        return inWord
            ? new CommandLineWords(complete, word.ToString(), quoted || quote != '\0')
            : new CommandLineWords(complete, string.Empty, CurrentQuoted: false);
    }
}
