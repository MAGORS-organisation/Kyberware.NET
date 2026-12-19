namespace Kyberware.Cli.Output;

/// <summary>
/// One column of a list: its header and how to read the cell text from an item. Used by the table and
/// CSV formats; JSON and YAML serialize the items themselves.
/// </summary>
/// <typeparam name="T">The item type of the list.</typeparam>
/// <param name="Header">The column header, plain text (never markup).</param>
/// <param name="Value">Reads the cell text from an item; <see langword="null"/> marks an absent value.</param>
/// <param name="AlignRight">
/// <see langword="true"/> to right-align the column in a table, for numbers and counts.
/// </param>
/// <param name="Literal">
/// <see langword="true"/> when CSV writes the value as it is: numbers that may be negative, and
/// server-generated values that must be copied exactly (one-time secrets). Every other CSV cell is
/// neutralized against spreadsheet formulas (<see cref="CsvWriter.NeutralizeCell"/>).
/// </param>
internal sealed record Column<T>(string Header, Func<T, string?> Value, bool AlignRight = false, bool Literal = false);
