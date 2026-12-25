using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Output;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>What one CSV file of the Firebase Dynamic Links export holds.</summary>
/// <param name="Rows">The rows in file order, those that cannot be used included.</param>
/// <param name="UnknownColumns">The names of the columns that Google's export guide does not list.</param>
/// <param name="MissingColumns">The fields of the guide that have no column.</param>
internal sealed record FirebaseExport(
    IReadOnlyList<FirebaseRow> Rows,
    IReadOnlyList<string> UnknownColumns,
    IReadOnlyList<FirebaseField> MissingColumns);

/// <summary>One Dynamic Link of the export: its cells, and the values that the import needs in another form.</summary>
internal sealed class FirebaseRow
{
    /// <summary>The cells that are not blank, trimmed.</summary>
    private readonly Dictionary<FirebaseField, string> _cells;

    /// <summary>Reads the cells of a record. When they cannot be used, the import row is marked invalid.</summary>
    /// <param name="row">The import row; it gets the short link as its <c>ref</c>.</param>
    /// <param name="cells">The cells that are not blank, trimmed.</param>
    public FirebaseRow(ImportRow row, Dictionary<FirebaseField, string> cells)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(cells);

        Row = row;
        _cells = cells;
        row.Ref = this[FirebaseField.ShortLink] ?? row.Ref;
        string? problem = ReadShortLink() ?? ReadDeepLink() ?? ReadApps() ?? ReadFlags();
        IsUsable = problem is null;
        if (problem is not null)
        {
            row.MarkInvalid(problem);
        }
    }

    /// <summary>The row of the import: its number, its <c>ref</c>, the link to create and the result.</summary>
    public ImportRow Row { get; }

    /// <summary>Whether every value that the import reads could be read.</summary>
    public bool IsUsable { get; }

    /// <summary>The normalized host of the short link; empty when it could not be read.</summary>
    public string Host { get; private set; } = string.Empty;

    /// <summary>The path before the slug, without slashes at its ends, for example <c>share</c>; empty when there is none.</summary>
    public string PathPrefix { get; private set; } = string.Empty;

    /// <summary>The last part of the path, as Kyberware spells slugs; empty when it could not be read.</summary>
    public string Slug { get; private set; } = string.Empty;

    /// <summary>The deep link; <see langword="null"/> when it could not be read.</summary>
    public Uri? DeepLink { get; private set; }

    /// <summary>The digits of the App Store id, or <see langword="null"/>.</summary>
    public string? AppStoreId { get; private set; }

    /// <summary>Whether iOS shows no preview page.</summary>
    public bool ForcedRedirect { get; private set; }

    /// <summary>Whether the link is archived.</summary>
    public bool Archived { get; private set; }

    /// <summary>The trimmed value of a field, or <see langword="null"/> when it is blank or has no column.</summary>
    /// <param name="field">The field.</param>
    public string? this[FirebaseField field] => _cells.GetValueOrDefault(field);

    /// <summary>Whether a URL is an http or https address.</summary>
    /// <param name="uri">The URL.</param>
    /// <returns><see langword="true"/> for http and https.</returns>
    private static bool IsWeb(Uri uri) => uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;

    /// <summary>A value of the file in quotes for a message.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value with nothing invisible left, in quotes.</returns>
    private static string Quote(string value) => "\"" + TerminalText.Reveal(value) + "\"";

    /// <summary>Reads a flag: true, false, yes, no, 1 or 0 in any case.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The flag, or <see langword="null"/> for any other value.</returns>
    private static bool? ParseFlag(string? value) => value?.ToLowerInvariant() switch
    {
        "true" or "yes" or "1" => true,
        "false" or "no" or "0" => false,
        _ => null,
    };

    /// <summary>Reads the host, the path and the slug of the short link.</summary>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    private string? ReadShortLink()
    {
        if (this[FirebaseField.ShortLink] is not { } shortLink)
        {
            return "The row has no " + FirebaseFields.Name(FirebaseField.ShortLink) + ".";
        }

        string address = shortLink.Contains("://", StringComparison.Ordinal) ? shortLink : "https://" + shortLink;
        string[] path = Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && IsWeb(uri) && uri.Query.Length + uri.Fragment.Length == 0
            ? uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            : [];
        if (path.Length == 0 || !HostNormalizer.TryNormalize(uri!.Host, out string host))
        {
            return "The " + FirebaseFields.Name(FirebaseField.ShortLink) + " is not an http or https address with a slug.";
        }

        string last = Uri.UnescapeDataString(path[^1]);
        if (!SlugPolicy.TryNormalize(last, out string slug))
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"The {FirebaseFields.Name(FirebaseField.ShortLink)} ends with {Quote(last)}, which cannot be a slug. "
                    + $"A slug has at most {SlugPolicy.MaxLength} letters, digits, hyphens and underscores.");
        }

        Host = host;
        PathPrefix = string.Join('/', path[..^1]);
        Slug = slug;
        return null;
    }

    /// <summary>Reads the deep link.</summary>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    private string? ReadDeepLink()
    {
        if (this[FirebaseField.DeepLink] is not { } deepLink)
        {
            return "The row has no " + FirebaseFields.Name(FirebaseField.DeepLink) + ".";
        }

        if (!Uri.TryCreate(deepLink, UriKind.Absolute, out Uri? uri) || !IsWeb(uri))
        {
            return "The " + FirebaseFields.Name(FirebaseField.DeepLink) + " is not an absolute http or https URL.";
        }

        DeepLink = uri;
        return null;
    }

    /// <summary>Checks the names of the apps and reads the App Store id.</summary>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    private string? ReadApps()
    {
        if (this[FirebaseField.AndroidPackage] is { } package && !AppInputs.IsBundleId(package, AppInputs.Android))
        {
            return Quote(package) + " is not an " + FirebaseFields.Name(FirebaseField.AndroidPackage) + ".";
        }

        if (this[FirebaseField.IosBundleId] is { } bundleId && !AppInputs.IsBundleId(bundleId, AppInputs.Ios))
        {
            return Quote(bundleId) + " is not an " + FirebaseFields.Name(FirebaseField.IosBundleId) + ".";
        }

        AppStoreId = AppInputs.NumericAppStoreId(this[FirebaseField.AppStoreId]);
        return this[FirebaseField.AppStoreId] is { } storeId && AppStoreId is null
            ? "The value " + Quote(storeId) + " of " + FirebaseFields.Name(FirebaseField.AppStoreId) + " is not a number."
            : null;
    }

    /// <summary>Reads the two flags.</summary>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    private string? ReadFlags()
    {
        foreach (FirebaseField field in new[] { FirebaseField.ForcedRedirect, FirebaseField.Archived })
        {
            if (this[field] is { } value && ParseFlag(value) is null)
            {
                return "The value " + Quote(value) + " of " + FirebaseFields.Name(field) + " is not true or false.";
            }
        }

        ForcedRedirect = ParseFlag(this[FirebaseField.ForcedRedirect]) is true;
        Archived = ParseFlag(this[FirebaseField.Archived]) is true;
        return null;
    }
}

/// <summary>
/// Reads one CSV file of the Firebase Dynamic Links export, as Google Takeout writes it, into rows of
/// <c>kyberware links import</c>. A problem with the whole file is a usage error; a row that cannot be used is
/// marked <see cref="ImportRowResult.Invalid"/>.
/// </summary>
/// <remarks>
/// <para>
/// The <c>ref</c> of a row is its short link, so a report lists the old address of each link next to the new
/// one, and <c>--resume</c> also works with a newer export whose rows are in another order.
/// </para>
/// <para>
/// Only what the mapping needs is checked here. The length of the slug, the addresses and the rules are checked
/// where every import checks them: in a dry run and by the server.
/// </para>
/// </remarks>
internal static class FirebaseExportReader
{
    /// <summary>The hint for a file that is not an export.</summary>
    private const string FileHint = "Give a CSV file of the Firebase Dynamic Links export as Google Takeout wrote it.";

    /// <summary>Reads an export.</summary>
    /// <param name="text">The CSV text, decoded.</param>
    /// <returns>The rows and what the header row says about the columns.</returns>
    /// <exception cref="CliException">
    /// The header has no short link or deep link, names a field twice or has another separator than the comma; a
    /// quoted value is never closed; or two rows have the same short link (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static FirebaseExport Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<string[]> records = CsvRecordReader.ReadAll(text);
        if (records.Count == 0)
        {
            return new FirebaseExport([], [], []);
        }

        (FirebaseField?[] columns, List<string> unknown, List<FirebaseField> missing) = ReadHeader(records[0]);
        List<FirebaseRow> rows = [];
        for (int r = 1; r < records.Count; r++)
        {
            string[] values = records[r];
            if (values.Length == 1 && string.IsNullOrWhiteSpace(values[0]))
            {
                continue;
            }

            // With another number of values than columns, no value can be told from another, so none is read.
            ImportRow row = new(r + 1);
            bool complete = values.Length == columns.Length;
            rows.Add(new FirebaseRow(row, complete ? ReadCells(columns, values) : []));
            if (!complete)
            {
                row.MarkInvalid(ImportReader.WrongLengthMessage(values.Length, columns.Length));
            }
        }

        ImportReader.EnsureUniqueRefs(rows.Select(row => row.Row));
        return new FirebaseExport(rows, unknown, missing);
    }

    /// <summary>The cells of a record that are not blank and whose column is known, trimmed.</summary>
    /// <param name="columns">The field per column.</param>
    /// <param name="values">The values of the record, one per column.</param>
    /// <returns>The cells by field.</returns>
    /// <remarks>
    /// The <c>'</c> that Kyberware puts before a formula in its own CSV output (<see cref="CsvWriter.RestoreCell"/>)
    /// is not looked for: Google wrote this file.
    /// </remarks>
    private static Dictionary<FirebaseField, string> ReadCells(FirebaseField?[] columns, string[] values)
    {
        Dictionary<FirebaseField, string> cells = [];
        for (int c = 0; c < columns.Length; c++)
        {
            if (columns[c] is FirebaseField field && !string.IsNullOrWhiteSpace(values[c]))
            {
                cells[field] = values[c].Trim();
            }
        }

        return cells;
    }

    /// <summary>Finds the field of every column.</summary>
    /// <param name="header">The header row.</param>
    /// <returns>The field per column, the names of the unknown columns, and the fields without a column.</returns>
    /// <exception cref="CliException">
    /// A required column is missing, two columns are the same field, or the values are not separated by commas.
    /// </exception>
    private static (FirebaseField?[] Columns, List<string> Unknown, List<FirebaseField> Missing) ReadHeader(string[] header)
    {
        FirebaseField?[] columns = new FirebaseField?[header.Length];
        Dictionary<FirebaseField, string> names = [];
        List<string> unknown = [];
        for (int c = 0; c < header.Length; c++)
        {
            string name = header[c].Trim();
            if (!FirebaseFields.TryMatch(name, out FirebaseField field))
            {
                unknown.Add(name.Length > 0 ? name : "column " + (c + 1).ToString(CultureInfo.InvariantCulture));
                continue;
            }

            if (!names.TryAdd(field, name))
            {
                throw new CliException(
                    "The columns \"" + TerminalText.Reveal(names[field]) + "\" and \"" + TerminalText.Reveal(name)
                        + "\" are the same field, " + FirebaseFields.Name(field) + ".",
                    ExitCodes.Usage);
            }

            columns[c] = field;
        }

        foreach (FirebaseField required in new[] { FirebaseField.ShortLink, FirebaseField.DeepLink })
        {
            if (!names.ContainsKey(required))
            {
                throw OtherSeparator(header) is { } separator
                    ? new CliException(
                        "The values of the file are separated by " + separator + ", not by commas.",
                        ExitCodes.Usage,
                        "Save the file with commas between the values.")
                    : new CliException("The file has no column \"" + FirebaseFields.Name(required) + "\".", ExitCodes.Usage, FileHint);
            }
        }

        return (columns, unknown, Enum.GetValues<FirebaseField>().Where(field => !names.ContainsKey(field)).ToList());
    }

    /// <summary>What separates the names of a header row that has no commas, as a spreadsheet program can save it.</summary>
    /// <param name="header">The header row.</param>
    /// <returns>The plural name of the separator, or <see langword="null"/> when the row does not look like that.</returns>
    private static string? OtherSeparator(string[] header) =>
        header is not [string line] ? null
            : line.Contains(';') ? "semicolons"
            : line.Contains('\t') ? "tabs"
            : null;
}
