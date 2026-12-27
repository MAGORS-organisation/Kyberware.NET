using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Reads the input of <c>kyberware links import</c>, NDJSON or CSV, into <see cref="ImportRow"/>s: one
/// per non-blank line or record, each with its row number, its <c>ref</c> and the members of the link
/// it describes. A row that cannot be used is marked <see cref="ImportRowResult.Invalid"/>; a problem
/// with the whole file is a usage error.
/// </summary>
/// <remarks>
/// <para>
/// NDJSON: one JSON object per line. A line with a <c>link</c> member is a bulk item (<c>ref</c>,
/// <c>link</c>); any other object is the link itself. The names of the members of a link are checked here, so
/// that a wrong name is found before the first batch is sent. The server checks the names at each level.
/// </para>
/// <para>
/// CSV: a header row names the columns, case-insensitively. The columns of <c>kyberware links list
/// --output csv</c> that describe no new link (<c>id</c>, <c>short_url</c>, <c>status</c>,
/// <c>routing</c>, <c>created_at</c>, <c>updated_at</c>, <c>qr_url</c>) are ignored, so an export can be
/// imported again. An empty cell is an absent value.
/// </para>
/// <para>
/// The CLI's CSV puts a <c>'</c> before text that a spreadsheet would read as a formula, at the start of a
/// cell and after every <c>;</c> and line break (<see cref="CsvWriter.NeutralizeCell"/>). Every CSV cell
/// passes <see cref="CsvWriter.RestoreCell"/> before it is read (before <c>tags</c> is split at <c>;</c>), so
/// titles such as <c>-50% off</c>, slugs such as <c>-sale</c> and tags such as <c>-a</c> come back as they
/// were. The one lossy case: a cell, or a part of it after a <c>;</c> or a line break, that really begins
/// with <c>'</c> followed by a formula start (<c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, also after spaces, a tab
/// or a CR), or by one double quote and a formula start, loses that <c>'</c>. NDJSON is read as it is.
/// </para>
/// </remarks>
internal static class ImportReader
{
    /// <summary>The NDJSON format.</summary>
    public const string Ndjson = "ndjson";

    /// <summary>The CSV format.</summary>
    public const string Csv = "csv";

    /// <summary>The detail of a row that is not a JSON object.</summary>
    public const string NotAnObjectMessage = "The row is not a JSON object.";

    /// <summary>The detail of a row with a surrogate that has no partner, for example <c>\ud83d</c> without <c>\ude00</c>.</summary>
    private const string HalfCharacterMessage = "A text in the row has only half of a character, for example of an emoji.";

    /// <summary>The members of a bulk item.</summary>
    public static IReadOnlyList<string> ItemMembers { get; } = ["ref", "link"];

    /// <summary>The members of a link, as <c>CreateLinkRequest</c> names them on the wire.</summary>
    public static IReadOnlyList<string> LinkMembers { get; } =
    [
        "domain_id", "slug", "title", "description", "target_url", "deeplink_path", "routing_rules", "og", "utm", "campaign_id",
        "tags", "starts_at", "expires_at", "expired_url", "is_active",
    ];

    /// <summary>The columns a CSV file may name, in the order the message lists them.</summary>
    public static IReadOnlyList<string> CsvColumns { get; } =
    [
        "target_url", "slug", "title", "description", "domain", "deeplink_path", "tags", "template", "starts_at", "expires_at",
        "expired_url", "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "og_title", "og_description",
        "og_image_url", "og_site_name", "og_type", "og_twitter_card", "is_active", "ref",
    ];

    /// <summary>The columns of a CSV export that are read past.</summary>
    public static IReadOnlyList<string> IgnoredCsvColumns { get; } = ["id", "short_url", "status", "routing", "created_at", "updated_at", "qr_url"];

    /// <summary>The CSV columns copied into the link under the same name.</summary>
    private static readonly string[] PlainColumns = ["target_url", "slug", "title", "description", "deeplink_path", "expired_url"];

    /// <summary>The CSV columns of the Open Graph metadata and the member each one sets.</summary>
    private static readonly (string Column, string Member)[] OgColumns =
    [
        ("og_title", "title"),
        ("og_description", "description"),
        ("og_image_url", "image_url"),
        ("og_site_name", "site_name"),
        ("og_type", "type"),
        ("og_twitter_card", "twitter_card"),
    ];

    /// <summary>The CSV columns of the UTM parameters, each the parameter's own name.</summary>
    private static readonly string[] UtmColumns = ["utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content"];

    /// <summary>The CSV columns that hold a time, read by <see cref="TimeArgument"/>.</summary>
    private static readonly string[] TimeColumns = ["starts_at", "expires_at"];

    /// <summary>How a row line is parsed: strict JSON without comments or trailing commas, nested at most 64 deep.</summary>
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 64 };

    /// <summary>The format a file name implies: <c>.ndjson</c> and <c>.jsonl</c> are NDJSON, <c>.csv</c> is CSV.</summary>
    /// <param name="path">The file name as typed.</param>
    /// <returns><see cref="Ndjson"/>, <see cref="Csv"/>, or <see langword="null"/> when the name says nothing.</returns>
    public static string? FormatOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ndjson" or ".jsonl" => Ndjson,
            ".csv" => Csv,
            _ => null,
        };
    }

    /// <summary>Reads the rows of an input.</summary>
    /// <param name="text">The input, decoded.</param>
    /// <param name="format"><see cref="Ndjson"/> or <see cref="Csv"/>.</param>
    /// <param name="zone">The zone of CSV times without an offset.</param>
    /// <returns>The rows in input order, and the ignored export columns of a CSV header in header order.</returns>
    /// <exception cref="CliException">
    /// The file holds a JSON array, its CSV header names an unknown column or a column twice, a quoted
    /// CSV value is never closed, or two rows share a <c>ref</c> (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static (List<ImportRow> Rows, List<string> IgnoredColumns) Read(string text, string format, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(zone);

        List<ImportRow> rows;
        List<string> ignored;
        if (string.Equals(format, Csv, StringComparison.Ordinal))
        {
            (rows, ignored) = ReadCsv(text, zone);
        }
        else
        {
            rows = ReadNdjson(text);
            ignored = [];
        }

        EnsureUniqueRefs(rows);
        return (rows, ignored);
    }

    /// <summary>The detail of a member the API does not know.</summary>
    /// <param name="name">The member name.</param>
    /// <returns>The detail.</returns>
    internal static string UnknownFieldMessage(string name) =>
        "Unknown field \"" + name + "\". Field names are snake_case, for example target_url.";

    /// <summary>The detail of a CSV row that has another number of values than the header has columns.</summary>
    /// <param name="values">The number of values.</param>
    /// <param name="columns">The number of columns.</param>
    /// <returns>The detail.</returns>
    internal static string WrongLengthMessage(int values, int columns) =>
        string.Create(CultureInfo.InvariantCulture, $"The row has {values} values, but the header has {columns} columns.");

    /// <summary>Reads NDJSON rows: one per non-blank line, numbered by the physical line.</summary>
    /// <param name="text">The input.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="CliException">The first non-blank character opens a JSON array.</exception>
    private static List<ImportRow> ReadNdjson(string text)
    {
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (c == '[')
            {
                throw new CliException("The file holds a JSON array; write one JSON object per line (NDJSON).", ExitCodes.Usage);
            }

            break;
        }

        List<ImportRow> rows = [];
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ImportRow row = new(i + 1);
            ReadNdjsonRow(row, line);
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Reads one NDJSON line into a row.</summary>
    /// <param name="row">The row.</param>
    /// <param name="line">The line.</param>
    private static void ReadNdjsonRow(ImportRow row, string line)
    {
        JsonObject? root = ParseObject(line, out string? problem);
        if (root is null)
        {
            row.MarkInvalid(problem ?? NotAnObjectMessage);
            return;
        }

        if (!root.ContainsKey("link"))
        {
            if (FirstUnknown(root, LinkMembers) is { } unknownMember)
            {
                row.MarkInvalid(UnknownFieldMessage(unknownMember));
                return;
            }

            row.Link = WithoutNulls(root);
            return;
        }

        if (FirstUnknown(root, ItemMembers) is { } unknownItemMember)
        {
            row.MarkInvalid(UnknownFieldMessage(unknownItemMember));
            return;
        }

        if (root.TryGetPropertyValue("ref", out JsonNode? reference) && reference is not null)
        {
            if (reference is not JsonValue value || !value.TryGetValue(out string? text))
            {
                row.MarkInvalid("The field \"ref\" must be a string.");
                return;
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                row.Ref = text;
            }
        }

        if (root["link"] is not JsonObject link)
        {
            row.MarkInvalid("The field \"link\" must be a JSON object.");
            return;
        }

        // Detached, so the line sent can wrap it in an item of its own.
        _ = root.Remove("link");
        if (FirstUnknown(link, LinkMembers) is { } unknownLinkMember)
        {
            row.MarkInvalid(UnknownFieldMessage(unknownLinkMember));
            return;
        }

        row.Link = WithoutNulls(link);
    }

    /// <summary>
    /// Removes the members of a link whose value is JSON <c>null</c>, which NDJSON writers often emit
    /// for an empty field: a <c>null</c> means the same as a missing member, and a <c>null</c> list such
    /// as <c>"tags": null</c> would otherwise reach the checks and the server as a list that is not there.
    /// </summary>
    /// <param name="link">The link; changed in place.</param>
    /// <returns>The same link.</returns>
    private static JsonObject WithoutNulls(JsonObject link)
    {
        foreach (string name in link.Where(member => member.Value is null).Select(member => member.Key).ToArray())
        {
            _ = link.Remove(name);
        }

        return link;
    }

    /// <summary>Parses a line as a JSON object, refusing a member that appears twice at the top or in <c>link</c>.</summary>
    /// <param name="line">The line.</param>
    /// <param name="problem">Why the line cannot be used, or <see langword="null"/>.</param>
    /// <returns>The object, or <see langword="null"/> when the line is not a usable JSON object.</returns>
    private static JsonObject? ParseObject(string line, out string? problem)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line, DocumentOptions);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = NotAnObjectMessage;
                return null;
            }

            string? duplicate = FirstDuplicate(root);
            if (duplicate is null && root.TryGetProperty("link", out JsonElement link) && link.ValueKind == JsonValueKind.Object)
            {
                duplicate = FirstDuplicate(link);
            }

            if (duplicate is not null)
            {
                problem = "The field \"" + duplicate + "\" appears twice.";
                return null;
            }

            // The parser accepts half of a character and fails only when somebody reads the text. This reads each text now.
            using Utf8JsonWriter everyText = new(Stream.Null);
            root.WriteTo(everyText);

            problem = null;
            return JsonObject.Create(root.Clone());
        }
        catch (JsonException)
        {
            problem = NotAnObjectMessage;
            return null;
        }
        catch (InvalidOperationException)
        {
            problem = HalfCharacterMessage;
            return null;
        }
    }

    /// <summary>The first member name that appears twice in an object.</summary>
    /// <param name="element">The object.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    private static string? FirstDuplicate(JsonElement element)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                return property.Name;
            }
        }

        return null;
    }

    /// <summary>The first member of an object that is not among the allowed names.</summary>
    /// <param name="value">The object.</param>
    /// <param name="allowed">The allowed names.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    private static string? FirstUnknown(JsonObject value, IReadOnlyList<string> allowed)
    {
        foreach (KeyValuePair<string, JsonNode?> member in value)
        {
            if (!allowed.Contains(member.Key, StringComparer.Ordinal))
            {
                return member.Key;
            }
        }

        return null;
    }

    /// <summary>Reads CSV rows: one per data record, numbered by the record (the header is 1).</summary>
    /// <param name="text">The input.</param>
    /// <param name="zone">The zone of times without an offset.</param>
    /// <returns>The rows and the ignored export columns.</returns>
    /// <exception cref="CliException">The header names an unknown column or a column twice, or a quoted value is never closed.</exception>
    private static (List<ImportRow> Rows, List<string> IgnoredColumns) ReadCsv(string text, TimeZoneInfo zone)
    {
        List<string[]> records = CsvRecordReader.ReadAll(text);
        List<ImportRow> rows = [];
        List<string> ignored = [];
        if (records.Count == 0)
        {
            return (rows, ignored);
        }

        string[] header = records[0].Select(name => name.Trim().ToLowerInvariant()).ToArray();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string name in header)
        {
            if (IgnoredCsvColumns.Contains(name, StringComparer.Ordinal))
            {
                ignored.Add(name);
            }
            else if (!CsvColumns.Contains(name, StringComparer.Ordinal))
            {
                throw new CliException(
                    "Unknown column \"" + name + "\". Columns: " + string.Join(", ", CsvColumns) + ".",
                    ExitCodes.Usage);
            }

            if (!seen.Add(name))
            {
                throw new CliException("The column \"" + name + "\" appears twice.", ExitCodes.Usage);
            }
        }

        for (int r = 1; r < records.Count; r++)
        {
            string[] fields = records[r];
            if (fields.Length == 1 && string.IsNullOrWhiteSpace(fields[0]))
            {
                continue;
            }

            ImportRow row = new(r + 1);
            rows.Add(row);
            if (fields.Length != header.Length)
            {
                row.MarkInvalid(WrongLengthMessage(fields.Length, header.Length));
                continue;
            }

            Dictionary<string, string> cells = new(StringComparer.Ordinal);
            for (int c = 0; c < header.Length; c++)
            {
                // Restored, then trimmed: " =x" is exported as "' =x" and still reads as "=x", as it always did.
                string value = CsvWriter.RestoreCell(fields[c]).Trim();
                if (value.Length > 0)
                {
                    cells[header[c]] = value;
                }
            }

            ReadCsvRow(row, cells, zone);
        }

        return (rows, ignored);
    }

    /// <summary>Turns the cells of a CSV record into the members of a link.</summary>
    /// <param name="row">The row.</param>
    /// <param name="cells">The non-empty cells by column name.</param>
    /// <param name="zone">The zone of times without an offset.</param>
    private static void ReadCsvRow(ImportRow row, Dictionary<string, string> cells, TimeZoneInfo zone)
    {
        if (cells.TryGetValue("ref", out string? reference))
        {
            row.Ref = reference;
        }

        JsonObject link = new();
        foreach (string column in PlainColumns)
        {
            if (cells.TryGetValue(column, out string? value))
            {
                link[column] = value;
            }
        }

        if (cells.TryGetValue("tags", out string? tags))
        {
            JsonArray list = new();
            foreach (string tag in tags.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                list.Add((JsonNode?)JsonValue.Create(tag));
            }

            link["tags"] = list;
        }

        foreach (string column in TimeColumns)
        {
            if (!cells.TryGetValue(column, out string? time))
            {
                continue;
            }

            try
            {
                link[column] = TimeArgument.Parse(time, zone).ToString("O", CultureInfo.InvariantCulture);
            }
            catch (CliException ex)
            {
                row.MarkInvalid(column + ": " + ex.Message);
                return;
            }
        }

        JsonObject utm = new();
        foreach (string column in UtmColumns)
        {
            if (cells.TryGetValue(column, out string? value))
            {
                utm[column] = value;
            }
        }

        if (utm.Count > 0)
        {
            link["utm"] = utm;
        }

        JsonObject og = new();
        foreach ((string column, string member) in OgColumns)
        {
            if (cells.TryGetValue(column, out string? value))
            {
                og[member] = value;
            }
        }

        if (og.Count > 0)
        {
            link["og"] = og;
        }

        if (cells.TryGetValue("is_active", out string? active))
        {
            if (!bool.TryParse(active, out bool isActive))
            {
                row.MarkInvalid("The value of is_active must be true or false.");
                return;
            }

            link["is_active"] = isActive;
        }

        row.DomainReference = cells.GetValueOrDefault("domain");
        row.TemplateReference = cells.GetValueOrDefault("template");
        row.Link = link;
    }

    /// <summary>Refuses two rows with the same <c>ref</c>, which would make results and resumes ambiguous.</summary>
    /// <param name="rows">The rows.</param>
    /// <exception cref="CliException"><c>ref "&lt;ref&gt;" appears on rows &lt;a&gt; and &lt;b&gt;.</c></exception>
    internal static void EnsureUniqueRefs(IEnumerable<ImportRow> rows)
    {
        Dictionary<string, int> first = new(StringComparer.Ordinal);
        foreach (ImportRow row in rows)
        {
            if (!first.TryAdd(row.Ref, row.Number))
            {
                throw new CliException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"ref \"{row.Ref}\" appears on rows {first[row.Ref]} and {row.Number}."),
                    ExitCodes.Usage);
            }
        }
    }
}
