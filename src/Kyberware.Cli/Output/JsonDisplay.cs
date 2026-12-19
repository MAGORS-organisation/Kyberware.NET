using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Kyberware.Cli.Output;

/// <summary>
/// Turns a JSON document into labels, cell text and CSV records, for the table and CSV renderings
/// of an object that has no hand-made columns (<see cref="IOutputWriter.WriteObject{T}"/>).
/// </summary>
internal static class JsonDisplay
{
    /// <summary>The CSV header used when the document is not an object or a list of objects.</summary>
    public const string ValueHeader = "value";

    /// <summary>Compact output with the same relaxed escaping as <see cref="OutputJson.Indented"/>.</summary>
    private static readonly JsonWriterOptions CompactWriter = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    /// <summary>
    /// Turns a wire-format member name into a label: <c>consent_mode</c> becomes <c>Consent mode</c>.
    /// </summary>
    /// <param name="name">The JSON member name.</param>
    /// <returns>The label.</returns>
    public static string Label(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (name.Length == 0)
        {
            return name;
        }

        string spaced = name.Replace('_', ' ');
        return string.Concat(spaced[..1].ToUpperInvariant(), spaced[1..]);
    }

    /// <summary>Lists the members of an object as label/value rows for a table.</summary>
    /// <param name="element">The object.</param>
    /// <returns>One row per member, in document order; empty when the element is not an object.</returns>
    public static IReadOnlyList<(string Label, string? Value)> Members(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        List<(string Label, string? Value)> rows = [];
        foreach (JsonProperty property in element.EnumerateObject())
        {
            rows.Add((Label(property.Name), ForTable(property.Value)));
        }

        return rows;
    }

    /// <summary>
    /// The text of a value in a table cell: strings as they are, numbers and booleans as their JSON
    /// tokens, a list of scalars joined with commas, other nested values as compact JSON.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The cell text, or <see langword="null"/> for JSON null and for an empty list.</returns>
    public static string? ForTable(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return ForCsv(value);
        }

        if (value.GetArrayLength() == 0)
        {
            return null;
        }

        List<string> parts = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return Compact(value);
            }

            parts.Add(ForCsv(item) ?? "null");
        }

        return string.Join(", ", parts);
    }

    /// <summary>
    /// The text of a value in a CSV field: strings as they are, numbers and booleans as their JSON
    /// tokens, objects and lists as compact JSON.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The field text, or <see langword="null"/> for JSON null.</returns>
    public static string? ForCsv(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Object or JsonValueKind.Array => Compact(value),
        _ => null,
    };

    /// <summary>
    /// Lays a document out as CSV records. An object gives its member names as the header and one
    /// record; a list of objects gives the union of their member names (in order of first appearance)
    /// and one record per object; anything else gives a single <see cref="ValueHeader"/> column.
    /// </summary>
    /// <remarks>
    /// The fields are final CSV cells: the text of <see cref="ForCsv"/>, where strings and nested values
    /// (compact JSON, whose start is never a formula character but whose <c>;</c> may be) are neutralized
    /// with <see cref="CsvWriter.NeutralizeCell"/>, while numbers and booleans stay their JSON tokens, so a
    /// negative number keeps its sign. The caller writes them as literal.
    /// </remarks>
    /// <param name="element">The document.</param>
    /// <returns>The header row and the data rows.</returns>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows) Tabulate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            List<string> names = [];
            List<string?> values = [];
            foreach (JsonProperty property in element.EnumerateObject())
            {
                names.Add(property.Name);
                values.Add(CsvCell(property.Value));
            }

            IReadOnlyList<IReadOnlyList<string?>> single = [values];
            return (names, single);
        }

        if (element.ValueKind == JsonValueKind.Array && IsListOfObjects(element))
        {
            List<string> headers = [];
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonElement item in element.EnumerateArray())
            {
                foreach (JsonProperty property in item.EnumerateObject())
                {
                    if (seen.Add(property.Name))
                    {
                        headers.Add(property.Name);
                    }
                }
            }

            List<IReadOnlyList<string?>> rows = [];
            foreach (JsonElement item in element.EnumerateArray())
            {
                string?[] row = new string?[headers.Count];
                for (int i = 0; i < headers.Count; i++)
                {
                    row[i] = item.TryGetProperty(headers[i], out JsonElement value) ? CsvCell(value) : null;
                }

                rows.Add(row);
            }

            return (headers, rows);
        }

        List<IReadOnlyList<string?>> scalars = [];
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                scalars.Add([CsvCell(item)]);
            }
        }
        else
        {
            scalars.Add([CsvCell(element)]);
        }

        string[] valueHeader = [ValueHeader];
        return (valueHeader, scalars);
    }

    /// <summary>
    /// The CSV cell of a value: <see cref="ForCsv"/>, neutralized (<see cref="CsvWriter.NeutralizeCell"/>) for
    /// strings, objects and lists; numbers and booleans as their JSON tokens.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The cell, or <see langword="null"/> for JSON null.</returns>
    private static string? CsvCell(JsonElement value)
    {
        string? text = ForCsv(value);
        return text is not null && value.ValueKind is JsonValueKind.String or JsonValueKind.Object or JsonValueKind.Array
            ? CsvWriter.NeutralizeCell(text)
            : text;
    }

    /// <summary>Whether every item of a non-empty list is an object.</summary>
    /// <param name="element">The list.</param>
    /// <returns><see langword="true"/> for a non-empty list of objects.</returns>
    private static bool IsListOfObjects(JsonElement element)
    {
        if (element.GetArrayLength() == 0)
        {
            return false;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Writes an element as compact JSON with relaxed escaping.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The JSON text on one line.</returns>
    private static string Compact(JsonElement element)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, CompactWriter))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
