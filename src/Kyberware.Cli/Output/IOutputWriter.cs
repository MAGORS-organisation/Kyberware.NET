using Kyberware.Cli.Http;

namespace Kyberware.Cli.Output;

/// <summary>
/// Everything a command shows the user goes through this interface, so one <c>--output</c> switch
/// changes the shape of every command the same way.
/// </summary>
/// <remarks>
/// <para>
/// Data (<see cref="WriteList{T}"/>, <see cref="WriteDetails{T}"/>, <see cref="WriteObject{T}"/>) goes
/// to standard output. In the <see cref="OutputFormat.Table"/> format it is laid out for a terminal; in
/// <see cref="OutputFormat.Json"/> and <see cref="OutputFormat.Yaml"/> the item or object itself is
/// serialized in the API wire format; in <see cref="OutputFormat.Csv"/> the columns or labels become
/// the header row.
/// </para>
/// <para>
/// Status lines open with a symbol from <see cref="StatusSymbols"/> followed by the text. In the
/// machine formats every status line goes to standard error, so standard output stays parseable.
/// Warnings and errors always go to standard error.
/// </para>
/// <para>
/// Every value is written as plain text: it is never interpreted as Spectre markup (neither
/// <c>[style]</c> tags nor <c>:emoji:</c> codes) and its control characters are replaced, so data from
/// the server can inject neither markup nor terminal escape sequences.
/// </para>
/// <para>
/// Every CSV data cell is text and is neutralized against spreadsheet formulas
/// (<see cref="CsvWriter.NeutralizeCell"/>), unless it is marked literal: a number that may be negative,
/// or a server-generated value that must be copied exactly.
/// </para>
/// </remarks>
internal interface IOutputWriter
{
    /// <summary>The format this writer produces.</summary>
    OutputFormat Format { get; }

    /// <summary>Writes a list of items.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items, in display order.</param>
    /// <param name="columns">
    /// The table and CSV columns. JSON and YAML serialize the items instead. CSV neutralizes the cells of
    /// every column not marked <see cref="Column{T}.Literal"/>.
    /// </param>
    /// <param name="emptyMessage">
    /// The sentence a table shows when there are no items, or <see langword="null"/> for a generic one.
    /// The machine formats write an empty document instead.
    /// </param>
    void WriteList<T>(IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns, string? emptyMessage = null);

    /// <summary>Writes one object as a label/value block.</summary>
    /// <typeparam name="T">The object type.</typeparam>
    /// <param name="data">The object serialized by the JSON and YAML formats.</param>
    /// <param name="rows">
    /// The rows a table shows, in order; a <see langword="null"/> value marks an absent value. CSV uses
    /// the labels as the header row and the values as the single data row.
    /// </param>
    /// <param name="literal">
    /// The labels of the rows whose CSV value is written as it is, such as a one-time secret, or
    /// <see langword="null"/> for none. Every other value is text and is neutralized.
    /// </param>
    void WriteDetails<T>(T data, IReadOnlyList<(string Label, string? Value)> rows, IReadOnlyCollection<string>? literal = null);

    /// <summary>
    /// Writes one object. JSON and YAML serialize it; a table shows its top-level members as a
    /// label/value block; CSV writes its top-level member names as the header row, neutralizes string
    /// and nested values and keeps numbers and booleans as they are (<see cref="JsonDisplay.Tabulate"/>).
    /// </summary>
    /// <typeparam name="T">The object type.</typeparam>
    /// <param name="data">The object to write.</param>
    void WriteObject<T>(T data);

    /// <summary>
    /// Writes a further label/value block below the data of a table: a blank line, the bold heading
    /// when there is one, then the rows. Writes nothing in the JSON, YAML and CSV formats, whose
    /// document already carries the data.
    /// </summary>
    /// <param name="heading">The heading, plain text, or <see langword="null"/> for a block without one.</param>
    /// <param name="rows">The rows, in order; a <see langword="null"/> value marks an absent value.</param>
    void WriteSection(string? heading, IReadOnlyList<(string Label, string? Value)> rows);

    /// <summary>
    /// Writes a section of plain lines below the data of a table: a blank line, the bold heading, then
    /// every line indented by two spaces. Writes nothing in the JSON, YAML and CSV formats.
    /// </summary>
    /// <param name="heading">The heading, plain text.</param>
    /// <param name="lines">The lines, plain text.</param>
    void WriteSectionLines(string heading, IReadOnlyList<string> lines);

    /// <summary>
    /// Writes a section that holds a list below the data of a table: a blank line, the bold heading,
    /// then the list as a table (or the generic empty message). Writes nothing in the JSON, YAML and
    /// CSV formats.
    /// </summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="heading">The heading, plain text.</param>
    /// <param name="items">The items, in display order.</param>
    /// <param name="columns">The table columns.</param>
    void WriteSectionList<T>(string heading, IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns);

    /// <summary>
    /// Writes a heading line to standard output: the bold text, then two spaces and the dim note when
    /// there is one, for example <c>Kyberware setup  · kyberware.example.com · workspace Default</c>.
    /// Writes nothing in the JSON, YAML and CSV formats.
    /// </summary>
    /// <param name="text">The heading, plain text.</param>
    /// <param name="note">The note after it, plain text, or <see langword="null"/> for none.</param>
    void WriteHeading(string text, string? note);

    /// <summary>
    /// Writes a checklist to standard output: a blank line, the heading line as
    /// <see cref="WriteHeading"/> writes it, then per item two spaces, the colored
    /// mark, a space, the label padded to <see cref="ChecklistLayout.LabelWidth"/> and the text, and
    /// below it each detail indented under the text, its dim label padded to
    /// <see cref="ChecklistLayout.DetailLabelWidth"/>. Lines are never broken, however long. Writes
    /// nothing in the JSON, YAML and CSV formats.
    /// </summary>
    /// <param name="heading">The heading, plain text.</param>
    /// <param name="note">The note after the heading, plain text, or <see langword="null"/> for none.</param>
    /// <param name="items">The items, in order.</param>
    /// <param name="layout">The column widths, shared by the checklists of one screen.</param>
    void WriteChecklist(string heading, string? note, IReadOnlyList<ChecklistItem> items, ChecklistLayout layout);

    /// <summary>
    /// Writes values the user copies, such as a DNS record or a new key, to standard output: a blank
    /// line and the bold heading when there is one, then per row two spaces, the label padded to the
    /// longest label, two spaces and the value. A line is never broken, however long, so a copied value
    /// stays whole. Writes nothing in the JSON, YAML and CSV formats, whose document carries the values.
    /// </summary>
    /// <param name="heading">The heading, plain text, or <see langword="null"/> for rows without one.</param>
    /// <param name="rows">The rows, in order; labels and values are plain text.</param>
    void WriteCopyable(string? heading, IReadOnlyList<(string Label, string Value)> rows);

    /// <summary>Writes <c>✓ message</c>: something succeeded.</summary>
    /// <param name="message">The sentence to show, plain text.</param>
    void Success(string message);

    /// <summary>Writes <c>! message</c> to standard error: something needs the user's attention.</summary>
    /// <param name="message">The sentence to show, plain text.</param>
    void Warning(string message);

    /// <summary>Writes <c>· message</c>: neutral information.</summary>
    /// <param name="message">The sentence to show, plain text.</param>
    void Info(string message);

    /// <summary>
    /// Writes <c>✗ message</c> to standard error, the hint on the next line and, when
    /// <paramref name="verbose"/> is set, the trace identifier.
    /// </summary>
    /// <param name="error">The message, hint and exit code to report.</param>
    /// <param name="verbose"><see langword="true"/> when <c>--verbose</c> was given.</param>
    /// <param name="traceId">The server's trace identifier, or <see langword="null"/> when there is none.</param>
    void Error(CliError error, bool verbose, string? traceId);
}
