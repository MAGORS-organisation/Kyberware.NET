using System.Buffers;
using System.Text;

namespace Kyberware.Cli.Output;

/// <summary>
/// Writes RFC 4180 comma-separated values: a header row, one record per line, every record (the last
/// one included) terminated by CRLF.
/// </summary>
/// <remarks>
/// <para>
/// A field is enclosed in double quotes when it contains a comma, a double quote, CR or LF, or begins
/// or ends with white space (which some readers would otherwise trim); a double quote inside a quoted
/// field is doubled. A <see langword="null"/> value is an empty field.
/// </para>
/// <para>
/// Every data cell is text and is neutralized against spreadsheet formulas (<see cref="NeutralizeCell"/>):
/// at its start and after every <c>;</c>, CR and LF, text that begins with <c>=</c>, <c>+</c>, <c>-</c>,
/// <c>@</c> (also after leading spaces), a tab or a CR, or with one double quote followed by such a start,
/// gets a <c>'</c> in front. Excel opened by a double-click in a locale whose list separator is <c>;</c>
/// splits a comma-separated file at every <c>;</c> and, where a quote no longer opens a field, at line
/// breaks, so quoting alone cannot keep a formula out; there a split-off part that begins with the
/// doubled quote of the file opens and closes an empty quoted string, and the rest becomes the cell.
/// Only a cell marked literal (<see cref="Column{T}.Literal"/>) is written as it is: a
/// number that may be negative, or a server-generated value that must be copied exactly. Headers are
/// fixed CLI names and are written as they are. <c>kyberware links import</c> restores the cells
/// (<see cref="RestoreCell"/>). CSV is meant for spreadsheets; json and yaml carry exact values.
/// </para>
/// </remarks>
internal static class CsvWriter
{
    /// <summary>The record terminator required by RFC 4180.</summary>
    public const string RecordTerminator = "\r\n";

    /// <summary>Characters that force a field into double quotes.</summary>
    private static readonly SearchValues<char> SpecialCharacters = SearchValues.Create(",\"\r\n");

    /// <summary>Characters after which a spreadsheet may start a new cell: <c>;</c>, CR and LF.</summary>
    private static readonly SearchValues<char> CellBreaks = SearchValues.Create(";\r\n");

    /// <summary>Writes a list with the column headers as the header row.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items, one record each.</param>
    /// <param name="columns">
    /// The columns, in order. Every data field passes <see cref="Cell"/> with its column's
    /// <see cref="Column{T}.Literal"/> mark.
    /// </param>
    /// <returns>The CSV text.</returns>
    public static string Write<T>(IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(columns);

        StringBuilder builder = new();
        string?[] fields = new string?[columns.Count];

        for (int i = 0; i < columns.Count; i++)
        {
            fields[i] = columns[i].Header;
        }

        AppendRecord(builder, fields);

        foreach (T item in items)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                fields[i] = Cell(columns[i].Value(item), columns[i].Literal);
            }

            AppendRecord(builder, fields);
        }

        return builder.ToString();
    }

    /// <summary>Writes a header row followed by data rows.</summary>
    /// <param name="headers">The header row, written as it is.</param>
    /// <param name="rows">The data rows; a <see langword="null"/> value is an empty field.</param>
    /// <param name="literal">
    /// Per column, whether its data fields are written as they are, or <see langword="null"/> when every
    /// field is text. Every data field passes <see cref="Cell"/> with its column's mark.
    /// </param>
    /// <returns>The CSV text.</returns>
    /// <exception cref="ArgumentException"><paramref name="literal"/> does not hold one mark per header.</exception>
    public static string Write(
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string?>> rows,
        IReadOnlyList<bool>? literal = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (literal is not null && literal.Count != headers.Count)
        {
            throw new ArgumentException("The literal marks must hold one mark per header.", nameof(literal));
        }

        StringBuilder builder = new();
        AppendRecord(builder, headers);
        foreach (IReadOnlyList<string?> row in rows)
        {
            if (row.Count != headers.Count)
            {
                throw new ArgumentException("Every CSV row must hold one value per header.", nameof(rows));
            }

            string?[] fields = new string?[row.Count];
            for (int i = 0; i < row.Count; i++)
            {
                fields[i] = Cell(row[i], literal is not null && i < literal.Count && literal[i]);
            }

            AppendRecord(builder, fields);
        }

        return builder.ToString();
    }

    /// <summary>Formats one field, quoting it when RFC 4180 requires it.</summary>
    /// <param name="value">The field value; <see langword="null"/> is an empty field.</param>
    /// <returns>The field as written in the file.</returns>
    public static string FormatField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool quote = value.AsSpan().ContainsAny(SpecialCharacters)
            || char.IsWhiteSpace(value[0])
            || char.IsWhiteSpace(value[^1]);

        return quote ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>The text of one data cell: neutralized unless it is literal.</summary>
    /// <param name="value">The value; <see langword="null"/> is an empty field.</param>
    /// <param name="literal">
    /// <see langword="true"/> to keep the value as it is: a number that may be negative, or a
    /// server-generated value that must be copied exactly.
    /// </param>
    /// <returns>
    /// <see langword="null"/> for <see langword="null"/>, a literal value unchanged, any other value through
    /// <see cref="NeutralizeCell"/>.
    /// </returns>
    public static string? Cell(string? value, bool literal = false) =>
        value is null || literal ? value : NeutralizeCell(value);

    /// <summary>
    /// Neutralizes a spreadsheet formula prefix the way the server's own CSV export does: a value whose first
    /// character is <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a CR, or whose first character after one or
    /// more leading spaces is <c>=</c>, <c>+</c>, <c>-</c> or <c>@</c>, gets a <c>'</c> in front.
    /// </summary>
    /// <remarks>Idempotent: a value that begins with <c>'</c> is left as it is.</remarks>
    /// <param name="value">The value.</param>
    /// <returns>The formula-safe value; an empty value stays as it is.</returns>
    public static string NeutralizeFormula(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return StartsFormula(value) ? string.Concat("'", value) : value;
    }

    /// <summary>
    /// Applies <see cref="NeutralizeFormula"/> at the start of a value and at every position right after a
    /// <c>;</c>, CR or LF, each time to the rest of the value from there, so no part that a spreadsheet may
    /// split off starts a formula. A list joined with <c>;</c> is thereby neutralized item by item. At the
    /// same positions, one double quote followed by a formula start also gets a <c>'</c> in front: the file
    /// doubles that quote, and Excel, splitting at a <c>;</c> or a line break, reads the pair as an empty
    /// quoted string followed by the formula.
    /// </summary>
    /// <remarks>Idempotent. <see cref="RestoreCell"/> is the inverse.</remarks>
    /// <param name="value">The value.</param>
    /// <returns>The neutralized value; the same instance when nothing needed a <c>'</c>.</returns>
    public static string NeutralizeCell(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        StringBuilder? builder = null;
        int copied = 0;
        int start = 0;
        while (true)
        {
            if (StartsCellFormula(value.AsSpan(start)))
            {
                builder ??= new StringBuilder(value.Length + 4);
                builder.Append(value, copied, start - copied).Append('\'');
                copied = start;
            }

            int next = value.AsSpan(start).IndexOfAny(CellBreaks);
            if (next < 0)
            {
                break;
            }

            start += next + 1;
        }

        if (builder is null)
        {
            return value;
        }

        builder.Append(value, copied, value.Length - copied);
        return builder.ToString();
    }

    /// <summary>
    /// The inverse of <see cref="NeutralizeCell"/>, for CSV input: at the start of a value and right after every
    /// <c>;</c>, CR and LF, removes one <c>'</c> when <see cref="NeutralizeCell"/> would put that <c>'</c> in front
    /// of the text after it (a formula start, or one double quote followed by a formula start).
    /// </summary>
    /// <remarks>
    /// <c>RestoreCell(NeutralizeCell(x))</c> equals <c>x</c> for every <c>x</c> in which none of those positions
    /// already holds a <c>'</c> followed by such text; such a <c>'</c> is removed (the one lossy case).
    /// </remarks>
    /// <param name="value">The cell as read.</param>
    /// <returns>The value without the added <c>'</c>; the same instance when there was none.</returns>
    public static string RestoreCell(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        StringBuilder? builder = null;
        int copied = 0;
        int start = 0;
        while (true)
        {
            if (start < value.Length && value[start] == '\'' && StartsCellFormula(value.AsSpan(start + 1)))
            {
                builder ??= new StringBuilder(value.Length);
                builder.Append(value, copied, start - copied);
                copied = start + 1;
            }

            int next = value.AsSpan(start).IndexOfAny(CellBreaks);
            if (next < 0)
            {
                break;
            }

            start += next + 1;
        }

        if (builder is null)
        {
            return value;
        }

        builder.Append(value, copied, value.Length - copied);
        return builder.ToString();
    }

    /// <summary>
    /// Whether text starts a spreadsheet formula: its first character is <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a
    /// tab or a CR, or its first character after one or more leading spaces is <c>=</c>, <c>+</c>, <c>-</c> or
    /// <c>@</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> when <see cref="NeutralizeFormula"/> puts a <c>'</c> in front of it.</returns>
    private static bool StartsFormula(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        if (text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            return true;
        }

        ReadOnlySpan<char> trimmedStart = text.TrimStart(' ');
        return trimmedStart.Length < text.Length
            && !trimmedStart.IsEmpty
            && trimmedStart[0] is '=' or '+' or '-' or '@';
    }

    /// <summary>
    /// Whether text at a cell start (the start of a value, or right after a <c>;</c>, CR or LF) needs a <c>'</c> in
    /// front: it starts a formula (<see cref="StartsFormula"/>), or it is one double quote followed by a formula
    /// start. The file doubles that quote (<see cref="FormatField"/>); Excel, splitting the file at a <c>;</c> or a
    /// line break, reads the pair as an empty quoted string and the text after it as the cell, a formula. Two or
    /// more quotes leave a quote at the start of the cell, which is text.
    /// </summary>
    /// <param name="text">The text from the cell start on.</param>
    /// <returns><see langword="true"/> when <see cref="NeutralizeCell"/> puts a <c>'</c> in front of it.</returns>
    private static bool StartsCellFormula(ReadOnlySpan<char> text) =>
        StartsFormula(text) || (!text.IsEmpty && text[0] == '"' && StartsFormula(text[1..]));

    /// <summary>Appends one record and its terminator.</summary>
    /// <param name="builder">The text written so far.</param>
    /// <param name="fields">The fields of the record.</param>
    private static void AppendRecord(StringBuilder builder, IReadOnlyList<string?> fields)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(FormatField(fields[i]));
        }

        builder.Append(RecordTerminator);
    }
}
