using System.Globalization;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

/// <summary>An <see cref="OutputWriter"/> whose standard output and standard error are kept in memory.</summary>
internal sealed class OutputCapture : IDisposable
{
    private readonly StringWriter _stdout = new(CultureInfo.InvariantCulture);
    private readonly StringWriter _stderr = new(CultureInfo.InvariantCulture);

    public OutputCapture(OutputFormat format, bool colors = false)
    {
        Writer = new OutputWriter(ConsoleFactory.Create(_stdout, colors), ConsoleFactory.Create(_stderr, colors), format);
    }

    /// <summary>The writer under test.</summary>
    public OutputWriter Writer { get; }

    /// <summary>Everything written to standard output.</summary>
    public string Stdout => _stdout.ToString();

    /// <summary>Everything written to standard error.</summary>
    public string Stderr => _stderr.ToString();

    /// <summary>Standard output as lines without trailing spaces.</summary>
    public string[] StdoutLines => Lines(Stdout);

    /// <summary>Standard error as lines without trailing spaces.</summary>
    public string[] StderrLines => Lines(Stderr);

    /// <summary>Splits text into lines, drops trailing spaces and the empty piece after the last line break.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lines.</returns>
    public static string[] Lines(string text) => RawLines(text).Select(line => line.TrimEnd()).ToArray();

    /// <summary>Splits text into lines and drops the empty piece after the last line break; trailing spaces stay.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lines exactly as written.</returns>
    public static string[] RawLines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        int count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        return lines[..count];
    }

    public void Dispose()
    {
        _stdout.Dispose();
        _stderr.Dispose();
    }
}
