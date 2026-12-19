using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kyberware.Cli.Output;

/// <summary>
/// Writes a JSON document as block-style YAML.
/// </summary>
/// <remarks>
/// <para>
/// Emitting stays hand-written: the output is small, fixed in shape and must be deterministic, and
/// writing it needs no reflection. Reading YAML (the routing-rules files) uses YamlDotNet's
/// low-level parser instead, in <c>Kyberware.Cli.Rules.RulesYaml</c>; a document this emitter
/// writes reads back as the same JSON there.
/// </para>
/// <para>
/// The output is deterministic: members keep their JSON order, indentation is two spaces, lines end
/// with <c>\n</c>, list items start with <c>- </c>, and empty objects and arrays are written as
/// <c>{}</c> and <c>[]</c>.
/// </para>
/// <para>
/// A string is double-quoted whenever a YAML 1.1 or 1.2 parser could read it as something else: an
/// empty string, leading or trailing white space, a leading indicator character, <c>: </c> or
/// <c> #</c> inside, a trailing colon, a control character, or a value that looks like a boolean,
/// null or a number (<c>yes</c>, <c>off</c>, <c>~</c>, <c>0x1F</c>, <c>1e3</c>, <c>.inf</c>, a date).
/// Inside double quotes, backslash, quote and control characters are escaped. Numbers, booleans and
/// null are written as their JSON tokens, which are valid YAML scalars.
/// </para>
/// </remarks>
internal static class YamlEmitter
{
    /// <summary>One level of indentation.</summary>
    private const string Indent = "  ";

    /// <summary>The prefix of a list item.</summary>
    private const string ItemPrefix = "- ";

    /// <summary>Characters that change the meaning of a plain scalar when they come first.</summary>
    private static readonly SearchValues<char> LeadingIndicators = SearchValues.Create("-?:,[]{}#&*!|>'\"%@`");

    /// <summary>
    /// Plain words that YAML 1.1 or 1.2 resolve to a boolean, null or a special key, compared without
    /// regard to case.
    /// </summary>
    private static readonly HashSet<string> ReservedWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "~", "true", "false", "yes", "no", "on", "off", "y", "n", "<<", "=",
    };

    /// <summary>Writes a JSON element as a YAML document.</summary>
    /// <param name="element">The element to write.</param>
    /// <returns>The YAML text; every line, the last one included, ends with <c>\n</c>.</returns>
    public static string Emit(JsonElement element)
    {
        List<string> lines = [];
        AppendNode(element, lines);

        StringBuilder builder = new();
        foreach (string line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Formats a string as a YAML scalar, quoting it only when a plain scalar would be misread.</summary>
    /// <param name="value">The string value.</param>
    /// <returns>The value as written in YAML.</returns>
    public static string FormatString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return NeedsQuotes(value) ? Quote(value) : value;
    }

    /// <summary>Whether a string must be double-quoted to be read back as the same string.</summary>
    /// <param name="value">The string value.</param>
    /// <returns><see langword="true"/> when a plain scalar would be misread.</returns>
    public static bool NeedsQuotes(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length == 0)
        {
            return true;
        }

        char first = value[0];
        if (char.IsWhiteSpace(first) || char.IsWhiteSpace(value[^1]))
        {
            return true;
        }

        if (ReservedWords.Contains(value))
        {
            return true;
        }

        // Indicators change the scalar's meaning; a leading digit, sign or dot covers every number
        // form (1_000, 0x1F, 0o17, 1e3, -.inf, .nan, 1:30 sexagesimal) and every date or timestamp.
        if (LeadingIndicators.Contains(first) || char.IsAsciiDigit(first) || first is '+' or '.')
        {
            return true;
        }

        if (value[^1] == ':')
        {
            return true;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (NeedsEscape(c))
            {
                return true;
            }

            bool nextIsSpace = i + 1 < value.Length && value[i + 1] == ' ';
            if (c == ':' && nextIsSpace)
            {
                return true;
            }

            if (c == ' ' && i + 1 < value.Length && value[i + 1] == '#')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes a string as a double-quoted YAML scalar with the YAML escape sequences.</summary>
    /// <param name="value">The string value.</param>
    /// <returns>The quoted scalar.</returns>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        StringBuilder builder = new(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\0':
                    builder.Append("\\0");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\u0085':
                    builder.Append("\\N");
                    break;
                case '\u2028':
                    builder.Append("\\L");
                    break;
                case '\u2029':
                    builder.Append("\\P");
                    break;
                default:
                    if (NeedsEscape(c))
                    {
                        builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>Appends a node at relative indentation zero.</summary>
    /// <param name="element">The node.</param>
    /// <param name="lines">The lines written so far.</param>
    private static void AppendNode(JsonElement element, List<string> lines)
    {
        if (element.ValueKind == JsonValueKind.Object && element.GetPropertyCount() > 0)
        {
            AppendMapping(element, lines);
        }
        else if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0)
        {
            AppendSequence(element, lines);
        }
        else
        {
            lines.Add(FormatScalar(element));
        }
    }

    /// <summary>Appends the members of a non-empty object as <c>key: value</c> lines.</summary>
    /// <param name="element">The object.</param>
    /// <param name="lines">The lines written so far.</param>
    private static void AppendMapping(JsonElement element, List<string> lines)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string key = FormatString(property.Name);
            if (IsBlock(property.Value))
            {
                lines.Add(key + ":");
                AppendChild(property.Value, lines, Indent, Indent);
            }
            else
            {
                lines.Add(key + ": " + FormatScalar(property.Value));
            }
        }
    }

    /// <summary>Appends the items of a non-empty array as <c>- item</c> lines.</summary>
    /// <param name="element">The array.</param>
    /// <param name="lines">The lines written so far.</param>
    private static void AppendSequence(JsonElement element, List<string> lines)
    {
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (IsBlock(item))
            {
                AppendChild(item, lines, ItemPrefix, Indent);
            }
            else
            {
                lines.Add(ItemPrefix + FormatScalar(item));
            }
        }
    }

    /// <summary>
    /// Renders a nested node and appends its lines, the first one after <paramref name="firstPrefix"/>
    /// and the others after <paramref name="restPrefix"/>.
    /// </summary>
    /// <param name="element">The nested node.</param>
    /// <param name="lines">The lines written so far.</param>
    /// <param name="firstPrefix">The prefix of the first line: an indent or <c>- </c>.</param>
    /// <param name="restPrefix">The prefix of the following lines.</param>
    private static void AppendChild(JsonElement element, List<string> lines, string firstPrefix, string restPrefix)
    {
        List<string> child = [];
        AppendNode(element, child);
        for (int i = 0; i < child.Count; i++)
        {
            lines.Add((i == 0 ? firstPrefix : restPrefix) + child[i]);
        }
    }

    /// <summary>Whether a node is written as an indented block rather than on its key's line.</summary>
    /// <param name="element">The node.</param>
    /// <returns><see langword="true"/> for a non-empty object or array.</returns>
    private static bool IsBlock(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.GetPropertyCount() > 0,
        JsonValueKind.Array => element.GetArrayLength() > 0,
        _ => false,
    };

    /// <summary>Formats a scalar, or an empty object or array, for a single line.</summary>
    /// <param name="element">The node.</param>
    /// <returns>The YAML text of the node.</returns>
    private static string FormatScalar(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => FormatString(element.GetString() ?? string.Empty),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Object => "{}",
        JsonValueKind.Array => "[]",
        _ => "null",
    };

    /// <summary>Whether a character must be written as an escape sequence inside double quotes.</summary>
    /// <param name="c">The character.</param>
    /// <returns><see langword="true"/> for control characters, line separators and the byte order mark.</returns>
    private static bool NeedsEscape(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' or '\uFEFF';
}
