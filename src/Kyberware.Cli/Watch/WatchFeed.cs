using System.Text.Encodings.Web;
using System.Text.Json;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Writes the records of the feed to standard output as soon as they exist, raw (past Spectre's rendering) and flushed
/// after each: JSON as one compact object per line (NDJSON), YAML as one document per record, CSV as a header row and
/// one row per record.
/// </summary>
/// <remarks>
/// Every CSV field is neutralized against spreadsheet formulas (<see cref="CsvWriter.NeutralizeCell"/>) and, while
/// standard output is a terminal, then passes <see cref="TerminalText.CsvField"/>, as every CSV of the CLI does; the
/// feed holds only numbers, times and booleans, so neither rule changes anything today. A failure to write standard
/// output (the reader of a pipe went away) ends the command with E8 (<see cref="LocalFiles.StandardOutputFailed"/>).
/// </remarks>
internal sealed class WatchFeed
{
    /// <summary>
    /// The wire format on one line, with the encoder of the CLI's other JSON output: <c>+</c> in a time and
    /// non-ASCII letters stay as they are; quotes, backslashes and control characters are still escaped.
    /// </summary>
    private static readonly JsonSerializerOptions LineOptions = new(KyberwareJson.Default)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Standard output.</summary>
    private readonly TextWriter _writer;

    /// <summary>The format: JSON, YAML or CSV.</summary>
    private readonly OutputFormat _format;

    /// <summary>Whether standard output is a terminal, so CSV fields pass <see cref="TerminalText.CsvField"/>.</summary>
    private readonly bool _terminalCsv;

    /// <summary>Creates the feed.</summary>
    /// <param name="writer">Standard output.</param>
    /// <param name="format">The format: <see cref="OutputFormat.Json"/>, <see cref="OutputFormat.Yaml"/> or <see cref="OutputFormat.Csv"/>.</param>
    /// <param name="terminalCsv">Whether standard output is a terminal.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is the table format.</exception>
    public WatchFeed(TextWriter writer, OutputFormat format, bool terminalCsv)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (format is not (OutputFormat.Json or OutputFormat.Yaml or OutputFormat.Csv))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "The feed is written as JSON, YAML or CSV.");
        }

        _writer = writer;
        _format = format;
        _terminalCsv = terminalCsv;
    }

    /// <summary>Starts the feed: the CSV header row, also when no record follows.</summary>
    /// <exception cref="CliException">Standard output cannot be written (E8).</exception>
    public void Start()
    {
        if (_format == OutputFormat.Csv)
        {
            Emit(CsvRow(WatchRecord.CsvHeader));
        }
    }

    /// <summary>Writes one record and flushes.</summary>
    /// <param name="record">The record.</param>
    /// <exception cref="CliException">Standard output cannot be written (E8).</exception>
    public void Write(WatchRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        string text = _format switch
        {
            OutputFormat.Json => JsonSerializer.Serialize(record, LineOptions) + "\n",
            OutputFormat.Yaml => "---\n" + YamlEmitter.Emit(OutputJson.ToElement(record)),
            _ => CsvRow(record.CsvFields()),
        };
        Emit(text);
    }

    /// <summary>Flushes standard output, ignoring a failure: the feed ends anyway.</summary>
    public void TryFlush()
    {
        try
        {
            _writer.Flush();
        }
        catch (IOException)
        {
            // The reader went away; a failed write before this already ended the command.
        }
        catch (ObjectDisposedException)
        {
            // As above: standard output was closed.
        }
    }

    /// <summary>
    /// One CSV row and its terminator: each field neutralized (<see cref="CsvWriter.NeutralizeCell"/>) and, on a
    /// terminal, then passed through <see cref="TerminalText.CsvField"/>.
    /// </summary>
    /// <param name="fields">The fields; <see langword="null"/> is an empty field.</param>
    /// <returns>The row.</returns>
    private string CsvRow(IReadOnlyList<string?> fields) =>
        string.Join(
            ',',
            fields.Select(field => CsvWriter.FormatField(
                field is null ? null
                : _terminalCsv ? TerminalText.CsvField(CsvWriter.NeutralizeCell(field))
                : CsvWriter.NeutralizeCell(field))))
            + CsvWriter.RecordTerminator;

    /// <summary>Writes text to standard output and flushes.</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="CliException">Standard output cannot be written (E8).</exception>
    private void Emit(string text)
    {
        try
        {
            _writer.Write(text);
            _writer.Flush();
        }
        catch (IOException ex)
        {
            throw LocalFiles.StandardOutputFailed(WatchTexts.FeedThing, ex);
        }
    }
}
