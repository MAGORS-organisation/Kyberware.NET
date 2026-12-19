using Spectre.Console;

namespace Kyberware.Cli.Output;

/// <summary>
/// Creates the Spectre.Console consoles the CLI writes through: one over standard output, one over
/// standard error, or one over a <see cref="StringWriter"/> in tests.
/// </summary>
internal static class ConsoleFactory
{
    /// <summary>
    /// The width used when the writer is not a terminal (a file, a pipe or a test buffer): so wide that
    /// Spectre never breaks a line, and fixed so the output does not depend on the machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A file or a pipe has no screen whose width a line break could serve. A break at a narrower fixed
    /// width cut a long status line, hint or table row in the middle of a sentence, left a space at the
    /// end of the line and lost the indent of the rest, so logs and scripts held broken text. At this
    /// width every line stays whole and a table keeps its natural width. A terminal keeps its own width,
    /// and Spectre wraps there as before.
    /// </para>
    /// <para>
    /// The width is safe only because nothing the CLI renders grows to the console width: tables and
    /// grids are not expanded, text is left-aligned, and no rule, panel or other full-width widget is
    /// used. Such a renderable would fill a line of this width with spaces. A table still pads every
    /// cell to its column, which here is as wide as the longest value, so <see cref="OutputWriter"/>
    /// leaves the spaces at the end of its lines out (<see cref="TrimmedRenderable"/>).
    /// </para>
    /// </remarks>
    public const int NonTerminalWidth = 1_000_000;

    /// <summary>Creates a console over a writer.</summary>
    /// <param name="writer">Where the console writes.</param>
    /// <param name="colors">
    /// The decision of <see cref="ColorPolicy.UseColors"/>. When <see langword="false"/> the console
    /// writes no ANSI escape sequence at all: no color, no bold, no dim, no cursor movement.
    /// </param>
    /// <returns>The console.</returns>
    /// <remarks>
    /// For the process's own standard output or standard error with colors allowed, Spectre detects
    /// what the terminal supports (and on Windows switches on virtual terminal processing). For any
    /// other writer with colors allowed, ANSI with the standard 16 colors is forced, so a test can
    /// observe the escape sequences. Spectre's environment enrichers are off: the color decision is
    /// <see cref="ColorPolicy"/>'s alone. A terminal keeps the width Spectre reads from it; any other
    /// writer gets <see cref="NonTerminalWidth"/>, at which Spectre breaks no line.
    /// </remarks>
    public static IAnsiConsole Create(TextWriter writer, bool colors)
    {
        ArgumentNullException.ThrowIfNull(writer);

        bool standardStream = IsStandardStream(writer);
        AnsiConsoleSettings settings = new()
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = !colors ? AnsiSupport.No : standardStream ? AnsiSupport.Detect : AnsiSupport.Yes,
            ColorSystem = !colors
                ? ColorSystemSupport.NoColors
                : standardStream ? ColorSystemSupport.Detect : ColorSystemSupport.Standard,
            Interactive = standardStream ? InteractionSupport.Detect : InteractionSupport.No,
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
        };

        IAnsiConsole console = AnsiConsole.Create(settings);
        if (!IsTerminal(writer))
        {
            console.Profile.Width = NonTerminalWidth;
        }

        return console;
    }

    /// <summary>Whether the writer is the process's standard output or standard error.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns><see langword="true"/> for <see cref="Console.Out"/> or <see cref="Console.Error"/>.</returns>
    private static bool IsStandardStream(TextWriter writer) =>
        ReferenceEquals(writer, Console.Out) || ReferenceEquals(writer, Console.Error);

    /// <summary>Whether the writer reaches a terminal rather than a file, a pipe or a buffer.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns><see langword="true"/> when the writer is a standard stream that is not redirected.</returns>
    private static bool IsTerminal(TextWriter writer)
    {
        if (ReferenceEquals(writer, Console.Out))
        {
            return !Console.IsOutputRedirected;
        }

        if (ReferenceEquals(writer, Console.Error))
        {
            return !Console.IsErrorRedirected;
        }

        return false;
    }
}
