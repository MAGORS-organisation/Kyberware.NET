using System.Buffers;
using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Kyberware.Cli.Output;

/// <summary>
/// Makes a value from the user or the server safe to print on a terminal.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Sanitize(string)"/> turns tabs into spaces and every other control character (C0 and C1,
/// ESC included) into U+FFFD, so a link title or a problem detail cannot move the cursor, retitle the
/// window or hide text with an escape sequence. Line breaks are kept only where the caller splits on
/// them (<see cref="SplitLines(string)"/>).
/// </para>
/// <para>
/// Prefer rendering a sanitized value as a Spectre <see cref="Text"/>, as <see cref="OutputWriter"/>
/// does. Where a value must be embedded in markup, use <see cref="Escape(string)"/>; note that markup
/// still expands emoji codes such as <c>:check_mark:</c> inside an escaped value.
/// </para>
/// </remarks>
internal static class TerminalText
{
    /// <summary>The character shown in place of a control character.</summary>
    public const char Replacement = '\uFFFD';

    /// <summary>
    /// Escapes a single-line value for use inside Spectre markup: control characters are replaced and
    /// square brackets doubled with <see cref="Markup.Escape(string)"/>.
    /// </summary>
    /// <param name="value">The plain text value.</param>
    /// <returns>Markup that renders as the value, with control characters replaced.</returns>
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Markup.Escape(Sanitize(value));
    }

    /// <summary>
    /// Makes every character of a value visible: <see cref="Sanitize(string)"/>, then every Unicode
    /// format character (category Cf, such as a bidirectional override, a zero-width space or a tag
    /// character) and every unpaired surrogate replaced with U+FFFD. A name that cannot be typed, for
    /// example one with U+202E, is shown this way in a confirmation question, so the hidden characters
    /// are marked instead of reordering or hiding the text around them.
    /// </summary>
    /// <param name="value">The plain text value.</param>
    /// <returns>The value with nothing invisible left; the same instance when there was nothing to replace.</returns>
    public static string Reveal(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        string sanitized = Sanitize(value);
        StringBuilder? builder = null;
        Span<char> buffer = stackalloc char[2];
        int index = 0;
        while (index < sanitized.Length)
        {
            OperationStatus status = Rune.DecodeFromUtf16(sanitized.AsSpan(index), out Rune rune, out int consumed);
            bool hidden = status != OperationStatus.Done || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format;
            if (hidden && builder is null)
            {
                builder = new StringBuilder(sanitized.Length);
                builder.Append(sanitized, 0, index);
            }

            if (builder is not null)
            {
                if (hidden)
                {
                    builder.Append(Replacement);
                }
                else
                {
                    int length = rune.EncodeToUtf16(buffer);
                    builder.Append(buffer[..length]);
                }
            }

            index += Math.Max(consumed, 1);
        }

        return builder?.ToString() ?? sanitized;
    }

    /// <summary>Replaces a tab with a space and every other control character, line breaks included, with U+FFFD.</summary>
    /// <param name="value">The plain text value.</param>
    /// <returns>The value without control characters; the same instance when there were none.</returns>
    public static string Sanitize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        int first = IndexOfUnsafe(value);
        if (first < 0)
        {
            return value;
        }

        StringBuilder builder = new(value.Length);
        builder.Append(value, 0, first);
        for (int i = first; i < value.Length; i++)
        {
            char c = value[i];
            builder.Append(c == '\t' ? ' ' : IsUnsafe(c) ? Replacement : c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Makes a CSV field safe for a terminal: every C0 and C1 control character other than a tab and a
    /// line feed (a carriage return included) becomes U+FFFD. Used only while standard output is a
    /// terminal; pipes and files get the fields unchanged. A line feed stays, and
    /// <see cref="CsvWriter"/> then quotes the field.
    /// </summary>
    /// <param name="value">The field value.</param>
    /// <returns>The value without those characters; the same instance when there were none.</returns>
    public static string CsvField(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        int first = -1;
        for (int i = 0; i < value.Length; i++)
        {
            if (IsUnsafeInText(value[i]))
            {
                first = i;
                break;
            }
        }

        if (first < 0)
        {
            return value;
        }

        StringBuilder builder = new(value.Length);
        builder.Append(value, 0, first);
        for (int i = first; i < value.Length; i++)
        {
            char c = value[i];
            builder.Append(IsUnsafeInText(c) ? Replacement : c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Whether a character of a CSV field or of a text download must not reach a terminal: a C0 or C1
    /// control character other than a tab and a line feed.
    /// </summary>
    /// <param name="c">The character.</param>
    /// <returns><see langword="true"/> when the character is shown as U+FFFD on a terminal.</returns>
    internal static bool IsUnsafeInText(char c) => char.IsControl(c) && c is not ('\t' or '\n');

    /// <summary>
    /// Splits text into lines on <c>\r\n</c>, <c>\n</c> or <c>\r</c>. A <see langword="null"/> or
    /// empty text yields one empty line.
    /// </summary>
    /// <param name="text">The text to split.</param>
    /// <returns>The lines, without their line breaks.</returns>
    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [string.Empty];
        }

        return text.ReplaceLineEndings("\n").Split('\n');
    }

    /// <summary>Finds the first character that <see cref="Sanitize(string)"/> replaces.</summary>
    /// <param name="value">The value to scan.</param>
    /// <returns>The index, or -1 when the value is safe.</returns>
    private static int IndexOfUnsafe(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (IsUnsafe(value[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether a character is a control character or a Unicode line or paragraph separator, which a
    /// terminal would act on instead of printing.
    /// </summary>
    /// <param name="c">The character.</param>
    /// <returns><see langword="true"/> when the character must not reach the terminal.</returns>
    public static bool IsUnsafe(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}
