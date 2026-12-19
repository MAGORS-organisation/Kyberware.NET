namespace Kyberware.Cli.Exports;

/// <summary>One file of an exported archive and the rows it holds.</summary>
/// <param name="Name">The name of the entry as the archive holds it, for example <c>links.ndjson</c>.</param>
/// <param name="Rows">
/// The rows: the number of <c>\n</c> bytes, plus one when the entry is not empty and does not end with one.
/// </param>
internal sealed record ExportEntry(string Name, long Rows);
