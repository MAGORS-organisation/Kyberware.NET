using System.Globalization;
using System.Text;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Splits CSV text into records and fields as RFC 4180 describes it: fields separated by commas,
/// records by CRLF or a bare LF, a field in double quotes may hold commas, line breaks and doubled
/// quotes. A line break after the last record ends it; it does not add an empty record.
/// </summary>
/// <remarks>
/// A quote inside a field that does not start with one is kept as text, as spreadsheet programs do.
/// A blank line comes back as a record with one empty field, so record numbers count it.
/// </remarks>
internal static class CsvRecordReader
{
    /// <summary>Reads every record.</summary>
    /// <param name="text">The CSV text, without a byte order mark.</param>
    /// <returns>The records in order, each the list of its fields.</returns>
    /// <exception cref="CliException">A quoted field is never closed (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static List<string[]> ReadAll(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<string[]> records = [];
        List<string> fields = [];
        StringBuilder field = new();
        bool quoted = false;
        bool inQuotes = false;
        bool pending = false;
        int quoteRecord = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = false;
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0 && !quoted:
                    inQuotes = true;
                    quoted = true;
                    pending = true;
                    quoteRecord = records.Count + 1;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    quoted = false;
                    pending = true;
                    break;
                case '\r' or '\n':
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    fields.Add(field.ToString());
                    records.Add([.. fields]);
                    fields.Clear();
                    field.Clear();
                    quoted = false;
                    pending = false;
                    break;
                default:
                    field.Append(c);
                    pending = true;
                    break;
            }
        }

        if (inQuotes)
        {
            throw new CliException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Record {quoteRecord} of the CSV file opens a quoted value that is never closed."),
                ExitCodes.Usage);
        }

        if (pending)
        {
            fields.Add(field.ToString());
            records.Add([.. fields]);
        }

        return records;
    }
}
