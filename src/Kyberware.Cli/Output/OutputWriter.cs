using System.Text.Json;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kyberware.Cli.Output;

/// <summary>
/// The <see cref="IOutputWriter"/> of the CLI: Spectre.Console tables and label/value blocks for
/// people, JSON, YAML and CSV for scripts.
/// </summary>
/// <remarks>
/// <para>
/// Tables are deliberately quiet: no border lines, two spaces between columns, a bold header row, and
/// right alignment where the column asks for it. Label/value blocks use the same spacing with bold
/// labels. An absent value is shown as a dim <c>-</c>. No line of either ends in spaces: the padding
/// Spectre gives the last column is left out (<see cref="TrimmedRenderable"/>).
/// </para>
/// <para>
/// No value ever passes through Spectre markup. Values are rendered as <see cref="Text"/>, which is
/// stricter than <see cref="Markup.Escape(string)"/>: besides <c>[style]</c> tags, markup also expands
/// emoji codes such as <c>:check_mark:</c>, which escaping does not prevent. Control characters are
/// replaced first (<see cref="TerminalText.Sanitize(string)"/>).
/// </para>
/// <para>
/// The machine formats are written straight to the console's underlying writer, past Spectre's
/// rendering and line wrapping, so the document reaches the pipe byte for byte. JSON and YAML escape
/// control characters themselves; CSV does not, so while standard output is a terminal every CSV
/// field passes <see cref="TerminalText.CsvField(string)"/>.
/// </para>
/// <para>
/// Every CSV data cell not marked literal is neutralized against spreadsheet formulas
/// (<see cref="CsvWriter.NeutralizeCell"/>). On a terminal the cell is neutralized first and then made
/// terminal-safe, once, so the terminal and a file show the same <c>'</c> (a leading CR becomes
/// <c>'</c> and U+FFFD).
/// </para>
/// <para>
/// A write to standard output that fails, for example because the disk is full, ends the command with
/// <see cref="LocalFiles.StandardOutputFailed"/>, as in an export. A message for standard error that cannot be
/// written is left out: the exit code still says how the command ended.
/// </para>
/// </remarks>
internal sealed class OutputWriter : IOutputWriter
{
    /// <summary>What a table shows for an empty list when the command gives no sentence of its own.</summary>
    public const string DefaultEmptyMessage = "Nothing to show.";

    /// <summary>What a table cell shows for an absent value.</summary>
    public const string AbsentValue = "-";

    /// <summary>Spaces between two columns of a table or a label/value block.</summary>
    private const int ColumnGap = 2;

    /// <summary>The indent of the second and later lines of a status line, under the text after the symbol.</summary>
    private const string ContinuationIndent = "  ";

    /// <summary>The indent of a checklist item and of a copyable row.</summary>
    private const string BlockIndent = "  ";

    /// <summary>What separates a heading from its note.</summary>
    private const string HeadingGap = "  ";

    /// <summary>Style of the <see cref="StatusSymbols.Success"/> symbol.</summary>
    private static readonly Style SuccessStyle = new(foreground: Color.Green);

    /// <summary>Style of the <see cref="StatusSymbols.Warning"/> symbol.</summary>
    private static readonly Style WarningStyle = new(foreground: Color.Yellow);

    /// <summary>Style of the <see cref="StatusSymbols.Error"/> symbol.</summary>
    private static readonly Style ErrorStyle = new(foreground: Color.Red);

    /// <summary>Style of the <see cref="StatusSymbols.Info"/> symbol, of absent values and of the trace identifier.</summary>
    private static readonly Style DimStyle = new(decoration: Decoration.Dim);

    /// <summary>Style of table headers and labels.</summary>
    private static readonly Style BoldStyle = new(decoration: Decoration.Bold);

    /// <summary>Standard output.</summary>
    private readonly StandardStream _stdout;

    /// <summary>Standard error.</summary>
    private readonly StandardStream _stderr;

    /// <summary>Whether every CSV field passes <see cref="TerminalText.CsvField(string)"/>.</summary>
    private readonly bool _terminalCsv;

    /// <summary>Creates the writer.</summary>
    /// <param name="stdout">The console over standard output, usually from <see cref="ConsoleFactory"/>.</param>
    /// <param name="stderr">The console over standard error, usually from <see cref="ConsoleFactory"/>.</param>
    /// <param name="format">The format of the data written to standard output.</param>
    /// <param name="terminalCsv">
    /// Whether standard output is a terminal, so every CSV field passes
    /// <see cref="TerminalText.CsvField(string)"/> before <see cref="CsvWriter"/> quotes it: JSON and
    /// YAML escape control characters, CSV does not. The record terminator stays CR LF. A pipe or a
    /// file (<see langword="false"/>) gets the fields without that replacement; neutralization applies
    /// to both.
    /// </param>
    public OutputWriter(IAnsiConsole stdout, IAnsiConsole stderr, OutputFormat format, bool terminalCsv = false)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(
                nameof(format),
                format,
                "The output format is not one of table, json, yaml or csv.");
        }

        _stdout = new StandardStream(stdout, static cause => throw LocalFiles.StandardOutputFailed("result", cause));
        _stderr = new StandardStream(stderr, static _ => { });
        Format = format;
        _terminalCsv = terminalCsv;
    }

    /// <inheritdoc/>
    public OutputFormat Format { get; }

    /// <summary>
    /// Where success and information lines go: standard output for a table, standard error for the
    /// machine formats.
    /// </summary>
    private StandardStream StatusConsole => Format == OutputFormat.Table ? _stdout : _stderr;

    /// <inheritdoc/>
    public void WriteList<T>(IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns, string? emptyMessage = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("A list needs at least one column.", nameof(columns));
        }

        switch (Format)
        {
            case OutputFormat.Json:
                WriteJson(items);
                break;
            case OutputFormat.Yaml:
                WriteYaml(items);
                break;
            case OutputFormat.Csv:
                _stdout.WriteRaw(ListCsv(items, columns));
                break;
            default:
                WriteTable(items, columns, emptyMessage);
                break;
        }
    }

    /// <inheritdoc/>
    public void WriteDetails<T>(T data, IReadOnlyList<(string Label, string? Value)> rows, IReadOnlyCollection<string>? literal = null)
    {
        ArgumentNullException.ThrowIfNull(rows);

        switch (Format)
        {
            case OutputFormat.Json:
                WriteJson(data);
                break;
            case OutputFormat.Yaml:
                WriteYaml(data);
                break;
            case OutputFormat.Csv:
                WriteDetailsCsv(rows, literal);
                break;
            default:
                WriteDetailsTable(rows);
                break;
        }
    }

    /// <inheritdoc/>
    public void WriteObject<T>(T data)
    {
        switch (Format)
        {
            case OutputFormat.Json:
                WriteJson(data);
                break;
            case OutputFormat.Yaml:
                WriteYaml(data);
                break;
            case OutputFormat.Csv:
                // Tabulate has neutralized the strings already and keeps numbers as they are.
                (IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows) =
                    JsonDisplay.Tabulate(OutputJson.ToElement(data));
                _stdout.WriteRaw(Csv(headers, rows, Enumerable.Repeat(true, headers.Count).ToArray()));
                break;
            default:
                WriteElementTable(OutputJson.ToElement(data));
                break;
        }
    }

    /// <inheritdoc/>
    public void WriteSection(string? heading, IReadOnlyList<(string Label, string? Value)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Format != OutputFormat.Table)
        {
            return;
        }

        _stdout.WriteLine();
        if (heading is not null)
        {
            WriteBoldLine(heading);
        }

        WriteDetailsTable(rows);
    }

    /// <inheritdoc/>
    public void WriteSectionLines(string heading, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(heading);
        ArgumentNullException.ThrowIfNull(lines);
        if (Format != OutputFormat.Table)
        {
            return;
        }

        _stdout.WriteLine();
        WriteBoldLine(heading);
        foreach (string line in lines)
        {
            foreach (string part in TerminalText.SplitLines(line))
            {
                WriteContinuation(_stdout, part);
            }
        }
    }

    /// <inheritdoc/>
    public void WriteSectionList<T>(string heading, IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns)
    {
        ArgumentNullException.ThrowIfNull(heading);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("A list needs at least one column.", nameof(columns));
        }

        if (Format != OutputFormat.Table)
        {
            return;
        }

        _stdout.WriteLine();
        WriteBoldLine(heading);
        WriteTable(items, columns, null);
    }

    /// <inheritdoc/>
    public void WriteHeading(string text, string? note)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Format != OutputFormat.Table)
        {
            return;
        }

        WriteHeadingLine(text, note);
    }

    /// <inheritdoc/>
    public void WriteChecklist(string heading, string? note, IReadOnlyList<ChecklistItem> items, ChecklistLayout layout)
    {
        ArgumentNullException.ThrowIfNull(heading);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(layout);
        if (Format != OutputFormat.Table)
        {
            return;
        }

        _stdout.WriteLine();
        WriteHeadingLine(heading, note);

        // "  " + mark + " ": the text and the details start in the same column.
        string detailIndent = new(' ', BlockIndent.Length + 2 + layout.LabelWidth);
        foreach (ChecklistItem item in items)
        {
            ArgumentNullException.ThrowIfNull(item);

            (string symbol, Style style) = MarkOf(item.Mark);
            string label = TerminalText.Sanitize(item.Label);
            string text = TerminalText.Sanitize(item.Text);
            string labelColumn = " " + label.PadRight(Math.Max(layout.LabelWidth, label.Length + 1));
            Paragraph line = new();
            Append(line, BlockIndent, null);
            Append(line, symbol, style);
            Append(line, labelColumn, null);
            Append(line, text, null);
            WriteUnbroken(line, BlockIndent.Length + symbol.Length + labelColumn.Length + text.Length);

            foreach ((string detailLabel, string detailValue) in item.Details)
            {
                string dimLabel = TerminalText.Sanitize(detailLabel);
                string padding = new(' ', Math.Max(layout.DetailLabelWidth - dimLabel.Length, 1));
                string value = TerminalText.Sanitize(detailValue);
                Paragraph detail = new();
                Append(detail, detailIndent, null);
                Append(detail, dimLabel, DimStyle);
                Append(detail, padding, null);
                Append(detail, value, null);
                WriteUnbroken(detail, detailIndent.Length + dimLabel.Length + padding.Length + value.Length);
            }
        }
    }

    /// <inheritdoc/>
    public void WriteCopyable(string? heading, IReadOnlyList<(string Label, string Value)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Format != OutputFormat.Table)
        {
            return;
        }

        if (heading is not null)
        {
            _stdout.WriteLine();
            WriteBoldLine(heading);
        }

        int labelWidth = 0;
        foreach ((string label, _) in rows)
        {
            labelWidth = Math.Max(labelWidth, TerminalText.Sanitize(label).Length);
        }

        foreach ((string rowLabel, string rowValue) in rows)
        {
            string label = TerminalText.Sanitize(rowLabel);
            string padding = new(' ', labelWidth - label.Length + ColumnGap);
            string value = TerminalText.Sanitize(rowValue);
            Paragraph line = new();
            Append(line, BlockIndent, null);
            Append(line, label, BoldStyle);
            Append(line, padding, null);
            Append(line, value, null);
            WriteUnbroken(line, BlockIndent.Length + label.Length + padding.Length + value.Length);
        }
    }

    /// <inheritdoc/>
    public void Success(string message) => WriteStatus(StatusConsole, StatusSymbols.Success, SuccessStyle, message);

    /// <inheritdoc/>
    public void Warning(string message) => WriteStatus(_stderr, StatusSymbols.Warning, WarningStyle, message);

    /// <inheritdoc/>
    public void Info(string message) => WriteStatus(StatusConsole, StatusSymbols.Info, DimStyle, message);

    /// <inheritdoc/>
    public void Error(CliError error, bool verbose, string? traceId)
    {
        ArgumentNullException.ThrowIfNull(error);

        WriteStatus(_stderr, StatusSymbols.Error, ErrorStyle, error.Message);

        if (!string.IsNullOrWhiteSpace(error.Hint))
        {
            foreach (string line in TerminalText.SplitLines(error.Hint))
            {
                WriteContinuation(_stderr, line);
            }
        }

        if (verbose && !string.IsNullOrWhiteSpace(traceId))
        {
            _stderr.Write(ContinuationIndent);
            _stderr.WriteLine("Trace ID: " + TerminalText.Sanitize(traceId), DimStyle);
        }
    }

    /// <summary>Writes a status line: the styled symbol, a space, then the text.</summary>
    /// <param name="console">Where to write.</param>
    /// <param name="symbol">One of <see cref="StatusSymbols"/>.</param>
    /// <param name="style">The style of the symbol.</param>
    /// <param name="message">The text; further lines are indented under the first.</param>
    private static void WriteStatus(IAnsiConsole console, string symbol, Style style, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        string[] lines = TerminalText.SplitLines(message);
        console.Write(symbol, style);
        console.WriteLine(" " + TerminalText.Sanitize(lines[0]));
        for (int i = 1; i < lines.Length; i++)
        {
            WriteContinuation(console, lines[i]);
        }
    }

    /// <summary>Writes a line indented under the text of a status line; an empty line stays empty.</summary>
    /// <param name="console">Where to write.</param>
    /// <param name="line">The plain text line.</param>
    private static void WriteContinuation(IAnsiConsole console, string line)
    {
        if (line.Length == 0)
        {
            console.WriteLine();
            return;
        }

        console.WriteLine(ContinuationIndent + TerminalText.Sanitize(line));
    }

    /// <summary>A table cell or a value line: the sanitized value with its line breaks, or a dim dash.</summary>
    /// <param name="value">The plain text value, or <see langword="null"/> when absent.</param>
    /// <returns>The renderable value.</returns>
    private static Text Value(string? value) => value is null
        ? new Text(AbsentValue, DimStyle)
        : new Text(string.Join('\n', TerminalText.SplitLines(value).Select(TerminalText.Sanitize)));

    /// <summary>A bold header or label.</summary>
    /// <param name="text">The plain text.</param>
    /// <returns>The renderable header.</returns>
    private static Text Bold(string text) => new(TerminalText.Sanitize(text), BoldStyle);

    /// <summary>Serializes a value as indented JSON to standard output.</summary>
    /// <typeparam name="T">The declared type of the value.</typeparam>
    /// <param name="value">The value.</param>
    private void WriteJson<T>(T value) => _stdout.WriteRaw(OutputJson.Serialize(value) + "\n");

    /// <summary>Serializes a value as YAML to standard output.</summary>
    /// <typeparam name="T">The declared type of the value.</typeparam>
    /// <param name="value">The value.</param>
    private void WriteYaml<T>(T value) => _stdout.WriteRaw(YamlEmitter.Emit(OutputJson.ToElement(value)));

    /// <summary>
    /// Writes label/value rows as CSV: the labels are the header row, the values the one record, every value
    /// text unless its label is literal.
    /// </summary>
    /// <param name="rows">The rows.</param>
    /// <param name="literal">The labels whose values are written as they are, or <see langword="null"/>.</param>
    private void WriteDetailsCsv(IReadOnlyList<(string Label, string? Value)> rows, IReadOnlyCollection<string>? literal)
    {
        string[] labels = new string[rows.Count];
        string?[] values = new string?[rows.Count];
        bool[] literals = new bool[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            (labels[i], values[i]) = rows[i];
            literals[i] = literal is not null && literal.Contains(labels[i], StringComparer.Ordinal);
        }

        _stdout.WriteRaw(Csv(labels, new IReadOnlyList<string?>[] { values }, literals));
    }

    /// <summary>
    /// A list as CSV: every cell neutralized unless its column is <see cref="Column{T}.Literal"/>, and made
    /// terminal-safe when standard output is a terminal.
    /// </summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items, one record each.</param>
    /// <param name="columns">The columns, in order.</param>
    /// <returns>The CSV text.</returns>
    private string ListCsv<T>(IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns)
    {
        if (!_terminalCsv)
        {
            return CsvWriter.Write(items, columns);
        }

        string[] headers = columns.Select(column => column.Header).ToArray();
        IEnumerable<IReadOnlyList<string?>> rows = items.Select(
            item => (IReadOnlyList<string?>)columns.Select(column => column.Value(item)).ToArray());
        return Csv(headers, rows, columns.Select(column => column.Literal).ToArray());
    }

    /// <summary>
    /// A header row and data rows as CSV: every field neutralized unless its column is literal, then, when
    /// standard output is a terminal, made terminal-safe, the headers included.
    /// </summary>
    /// <param name="headers">The header row.</param>
    /// <param name="rows">The data rows; a <see langword="null"/> value is an empty field.</param>
    /// <param name="literal">Per column, whether its fields are written without neutralization.</param>
    /// <returns>The CSV text; the record terminator stays CR LF.</returns>
    private string Csv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows, bool[] literal)
    {
        if (!_terminalCsv)
        {
            return CsvWriter.Write(headers, rows, literal);
        }

        // Neutralized first and made terminal-safe second, then written as literal: one pass each, so a
        // leading CR becomes ' and U+FFFD, the same ' a file shows.
        string[] safeHeaders = headers.Select(TerminalText.CsvField).ToArray();
        IEnumerable<IReadOnlyList<string?>> safeRows = rows.Select(
            row => (IReadOnlyList<string?>)row
                .Select((field, i) => field is null
                    ? null
                    : TerminalText.CsvField(i < literal.Length && literal[i] ? field : CsvWriter.NeutralizeCell(field)))
                .ToArray());
        return CsvWriter.Write(safeHeaders, safeRows, Enumerable.Repeat(true, headers.Count).ToArray());
    }

    /// <summary>Renders a list as a table, or the empty message when there are no items.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items.</param>
    /// <param name="columns">The columns.</param>
    /// <param name="emptyMessage">The sentence for an empty list, or <see langword="null"/>.</param>
    private void WriteTable<T>(IReadOnlyList<T> items, IReadOnlyList<Column<T>> columns, string? emptyMessage)
    {
        if (items.Count == 0)
        {
            WriteStatus(_stdout, StatusSymbols.Info, DimStyle, emptyMessage ?? DefaultEmptyMessage);
            return;
        }

        Table table = new()
        {
            Border = TableBorder.None,
            ShowHeaders = true,
            Expand = false,
        };

        for (int i = 0; i < columns.Count; i++)
        {
            table.AddColumn(new TableColumn(Bold(columns[i].Header))
            {
                Alignment = columns[i].AlignRight ? Justify.Right : Justify.Left,
                Padding = new Padding(0, 0, i == columns.Count - 1 ? 0 : ColumnGap, 0),
            });
        }

        foreach (T item in items)
        {
            IRenderable[] cells = new IRenderable[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                cells[i] = Value(columns[i].Value(item));
            }

            table.AddRow(cells);
        }

        _stdout.Write(new TrimmedRenderable(table));
    }

    /// <summary>Renders label/value rows as two aligned columns with bold labels.</summary>
    /// <param name="rows">The rows; nothing is written when there are none.</param>
    private void WriteDetailsTable(IReadOnlyList<(string Label, string? Value)> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        Grid grid = new();
        grid.AddColumn(new GridColumn { NoWrap = true, Padding = new Padding(0, 0, ColumnGap, 0) });
        grid.AddColumn(new GridColumn { Padding = new Padding(0, 0, 0, 0) });

        foreach ((string label, string? value) in rows)
        {
            grid.AddRow(new IRenderable[] { Bold(label), Value(value) });
        }

        _stdout.Write(new TrimmedRenderable(grid));
    }

    /// <summary>
    /// The table rendering of an arbitrary document: an object as a label/value block, a list of
    /// objects as one block per object separated by a blank line, anything else one value per line.
    /// </summary>
    /// <param name="element">The document.</param>
    private void WriteElementTable(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            WriteDetailsTable(JsonDisplay.Members(element));
            return;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            WriteValueLine(JsonDisplay.ForTable(element));
            return;
        }

        if (element.GetArrayLength() == 0)
        {
            WriteStatus(_stdout, StatusSymbols.Info, DimStyle, DefaultEmptyMessage);
            return;
        }

        bool first = true;
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (!first)
                {
                    _stdout.WriteLine();
                }

                WriteDetailsTable(JsonDisplay.Members(item));
            }
            else
            {
                WriteValueLine(JsonDisplay.ForTable(item));
            }

            first = false;
        }
    }

    /// <summary>Writes one value on a line of its own.</summary>
    /// <param name="value">The plain text value, or <see langword="null"/> when absent.</param>
    private void WriteValueLine(string? value)
    {
        _stdout.Write(Value(value));
        _stdout.WriteLine();
    }

    /// <summary>The symbol and style of a checklist mark.</summary>
    /// <param name="mark">The mark.</param>
    /// <returns>One of <see cref="StatusSymbols"/> and its style.</returns>
    private static (string Symbol, Style Style) MarkOf(ChecklistMark mark) => mark switch
    {
        ChecklistMark.Done => (StatusSymbols.Success, SuccessStyle),
        ChecklistMark.Attention => (StatusSymbols.Warning, WarningStyle),
        ChecklistMark.Failed => (StatusSymbols.Error, ErrorStyle),
        _ => (StatusSymbols.Info, DimStyle),
    };

    /// <summary>Adds plain text to a line, in a style; an empty text adds nothing.</summary>
    /// <param name="line">The line.</param>
    /// <param name="text">The sanitized text.</param>
    /// <param name="style">The style, or <see langword="null"/> for none.</param>
    private static void Append(Paragraph line, string text, Style? style)
    {
        if (text.Length > 0)
        {
            line.Append(text, style);
        }
    }

    /// <summary>Writes the bold heading of a section on a line of its own.</summary>
    /// <param name="heading">The heading, plain text.</param>
    private void WriteBoldLine(string heading)
    {
        _stdout.Write(Bold(heading));
        _stdout.WriteLine();
    }

    /// <summary>Writes a heading line: the bold text, then two spaces and the dim note when there is one.</summary>
    /// <param name="text">The heading, plain text.</param>
    /// <param name="note">The note, plain text, or <see langword="null"/>.</param>
    private void WriteHeadingLine(string text, string? note)
    {
        string bold = TerminalText.Sanitize(text);
        Paragraph line = new();
        Append(line, bold, BoldStyle);
        int length = bold.Length;
        if (note is not null)
        {
            string dim = TerminalText.Sanitize(note);
            Append(line, HeadingGap, null);
            Append(line, dim, DimStyle);
            length += HeadingGap.Length + dim.Length;
        }

        WriteUnbroken(line, length);
    }

    /// <summary>
    /// Writes one line to standard output without breaking it: the console width is raised for the
    /// write to at least the widest the line can be (two cells per character) and restored after it.
    /// A long value, such as a DNS record or a key, then stays on one line for copying; a narrow
    /// terminal may still wrap it visually.
    /// </summary>
    /// <param name="line">The line, without a line break.</param>
    /// <param name="length">The length of the line in characters.</param>
    private void WriteUnbroken(Paragraph line, int length)
    {
        Profile profile = _stdout.Profile;
        int width = profile.Width;
        int widest = (2 * length) + 1;
        bool raised = widest > width;
        if (raised)
        {
            profile.Width = widest;
        }

        try
        {
            _stdout.Write(line);
            _stdout.WriteLine();
        }
        finally
        {
            if (raised)
            {
                profile.Width = width;
            }
        }
    }

    /// <summary>Standard output or standard error: a console whose writes can fail.</summary>
    /// <param name="console">The console.</param>
    /// <param name="failed">What a failed write does.</param>
    private sealed class StandardStream(IAnsiConsole console, Action<IOException> failed) : IAnsiConsole
    {
        /// <inheritdoc/>
        public Profile Profile => console.Profile;

        /// <inheritdoc/>
        public IAnsiConsoleCursor Cursor => console.Cursor;

        /// <inheritdoc/>
        public IAnsiConsoleInput Input => console.Input;

        /// <inheritdoc/>
        public IExclusivityMode ExclusivityMode => console.ExclusivityMode;

        /// <inheritdoc/>
        public RenderPipeline Pipeline => console.Pipeline;

        /// <inheritdoc/>
        public void Clear(bool home) => Guard(() => console.Clear(home));

        /// <inheritdoc/>
        public void Write(IRenderable renderable) => Guard(() => console.Write(renderable));

        /// <inheritdoc/>
        public void WriteAnsi(Action<AnsiWriter> action) => Guard(() => console.WriteAnsi(action));

        /// <summary>Writes a machine-readable document past Spectre's rendering and wrapping.</summary>
        /// <param name="text">The complete document.</param>
        public void WriteRaw(string text) => Guard(() =>
        {
            Profile.Out.Writer.Write(text);
            Profile.Out.Writer.Flush();
        });

        private void Guard(Action write)
        {
            try
            {
                write();
            }
            catch (IOException cause)
            {
                failed(cause);
            }
        }
    }
}
