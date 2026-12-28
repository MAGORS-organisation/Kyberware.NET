using System.Text.RegularExpressions;

namespace Kyberware.ContractTests.Infrastructure;

/// <summary>
/// Reads a YAML file of <c>deploy/</c> as JSON, in which each scalar is a text.
/// </summary>
/// <remarks>
/// It knows the forms that these files use: maps and lists with an indent, lists in the notation of JSON, texts with and without
/// quotes on one line, anchors, aliases, and merged maps. It refuses each other form, so it never reads a file in a wrong way.
/// </remarks>
internal sealed partial class YamlFile
{
    private readonly List<Line> _lines;

    private readonly Dictionary<string, JsonNode> _anchors = new(StringComparer.Ordinal);

    private int _next;

    private YamlFile(string text) =>
        _lines = [.. text.Split('\n').Select((line, index) => new Line(index + 1, line.Length - line.TrimStart(' ').Length, WithoutComment(line).Trim())).Where(line => line.Text.Length > 0)];

    /// <summary>Reads a file.</summary>
    /// <param name="path">The path below the root of the checkout, with <c>/</c> between its parts.</param>
    internal static JsonObject Read(string path) => Parse(RepositoryLayout.Read(path));

    /// <summary>Reads a text.</summary>
    /// <param name="text">The text of a file that has a map.</param>
    internal static JsonObject Parse(string text)
    {
        YamlFile file = new(text);
        JsonObject root = file.Map(0);

        return file._next == file._lines.Count ? root : throw file.Refusal();
    }

    private JsonObject Map(int indent)
    {
        JsonObject members = [];
        JsonNode? merged = null;

        while (_next < _lines.Count && _lines[_next].Indent == indent)
        {
            Match entry = Entry().Match(_lines[_next].Text);
            string key = entry.Groups["key"].Value.Trim('"');

            if (!entry.Success || members.ContainsKey(key))
            {
                throw Refusal();
            }

            _next++;
            JsonNode value = Value(entry.Groups["value"].Value, indent, isInMap: true);

            if (key == "<<")
            {
                merged = value;
            }
            else
            {
                members.Add(key, value);
            }
        }

        // The members of the map itself are stronger than the merged ones.
        foreach ((string name, JsonNode? value) in merged?.AsObject() ?? [])
        {
            _ = members.TryAdd(name, value?.DeepClone());
        }

        return members;
    }

    private JsonArray List(int indent)
    {
        JsonArray items = [];

        while (_next < _lines.Count && _lines[_next] is { } line && line.Indent == indent && IsItem(line.Text))
        {
            string content = line.Text[1..].TrimStart();

            if (IsItem(content) || Entry().IsMatch(content))
            {
                // The first line of the block that the item has.
                _lines[_next] = new Line(line.Number, indent + line.Text.Length - content.Length, content);
                items.Add(Block());
            }
            else
            {
                _next++;
                items.Add(Value(content, indent, isInMap: false));
            }
        }

        return items;
    }

    private JsonNode Block()
    {
        Line first = _lines[_next];

        if (IsItem(first.Text))
        {
            return List(first.Indent);
        }

        if (Entry().IsMatch(first.Text))
        {
            return Map(first.Indent);
        }

        _next++;

        return Scalar(first.Text);
    }

    /// <param name="text">What stands after the key, or after the hyphen of a list.</param>
    /// <param name="indent">The indent of this key or hyphen.</param>
    /// <param name="isInMap">Whether it is a key. The list below a key can have the same indent as the key.</param>
    private JsonNode Value(string text, int indent, bool isInMap)
    {
        if (Anchor().Match(text) is { Success: true } anchor)
        {
            JsonNode value = Value(anchor.Groups["rest"].Value, indent, isInMap);
            _anchors.Add(anchor.Groups["name"].Value, value);

            return value;
        }

        if (text.Length > 0)
        {
            return text[0] == '*' && _anchors.TryGetValue(text[1..], out JsonNode? named) ? named.DeepClone() : Scalar(text);
        }

        bool hasBlock = _next < _lines.Count
            && (_lines[_next].Indent > indent || (isInMap && _lines[_next].Indent == indent && IsItem(_lines[_next].Text)));

        return hasBlock ? Block() : string.Empty;
    }

    /// <summary>A text, or a list or a map in the notation of JSON. The current line is already behind it.</summary>
    private JsonNode Scalar(string text)
    {
        try
        {
            return text[0] switch
            {
                '"' or '[' or '{' => JsonNode.Parse(text)!,
                '\'' when text.Length > 1 && text[^1] == '\'' => text[1..^1].Replace("''", "'", StringComparison.Ordinal),
                '\'' or '&' or '*' or '|' or '>' or '!' or '%' or '@' or '`' => throw new JsonException(),
                _ => text,
            };
        }
        catch (JsonException)
        {
            _next--;
            throw Refusal();
        }
    }

    private static bool IsItem(string text) => text == "-" || text.StartsWith("- ", StringComparison.Ordinal);

    private static string WithoutComment(string line)
    {
        char quote = '\0';

        for (int i = 0; i < line.Length; i++)
        {
            char previous = i == 0 ? ' ' : line[i - 1];

            if (quote == '\0')
            {
                if (line[i] == '#' && previous == ' ')
                {
                    return line[..i];
                }

                // A quotation mark inside a word is a part of the text.
                quote = line[i] is '"' or '\'' && previous is ' ' or '[' or '{' or ',' ? line[i] : quote;
            }
            else if (line[i] == '\\' && quote == '"')
            {
                i++;
            }
            else if (line[i] == quote)
            {
                quote = '\0';
            }
        }

        return line;
    }

    private NotSupportedException Refusal() =>
        new($"{nameof(YamlFile)} does not know the form of line {_lines[_next].Number}: `{_lines[_next].Text}`. Write it as the other lines of the file, or add the form.");

    [GeneratedRegex("^(?<key>[A-Za-z0-9_./<-]+|\"[^\"\\\\]+\"):(?: +(?<value>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Entry();

    [GeneratedRegex("^&(?<name>[A-Za-z0-9_-]+)(?: +(?<rest>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Anchor();

    /// <param name="Number">The number of the line in the file.</param>
    /// <param name="Indent">The spaces before the text.</param>
    /// <param name="Text">The text without a comment.</param>
    private sealed record Line(int Number, int Indent, string Text);
}
