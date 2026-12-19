using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Output;

/// <summary>
/// The characters <see cref="UnicodeChart"/> draws with. <see cref="Full"/> draws sparklines of eight heights and bars
/// in eighths of a cell. <see cref="Basic"/> uses only characters that Consolas, the font of the classic Windows
/// console, has: sparklines of three heights and bars in halves of a cell.
/// </summary>
/// <remarks>
/// The classic console (conhost) shows a character its font lacks as a box, and it takes such a character from another
/// font on some lines only, so one chart line can look right while the next shows boxes. Consolas lacks
/// <c>▁▂▃▅▆▇</c> and every eighth of a cell but <c>▌</c>.
/// </remarks>
internal sealed class ChartGlyphs
{
    /// <summary>The variable Windows Terminal sets in every session it starts.</summary>
    public const string WindowsTerminalVariable = "WT_SESSION";

    /// <summary>The variable VS Code, WezTerm and other terminals set to their name.</summary>
    public const string TerminalProgramVariable = "TERM_PROGRAM";

    /// <summary>The variable mintty and other terminals from Unix set to the terminal type.</summary>
    public const string TerminalTypeVariable = "TERM";

    /// <summary>Eight heights and eighths of a cell.</summary>
    public static readonly ChartGlyphs Full = new("▁▂▃▄▅▆▇█", '▄', "▏▎▍▌▋▊▉");

    /// <summary>Three heights (<c>_▄█</c>) and halves of a cell (<c>█▌</c>), all in Consolas.</summary>
    public static readonly ChartGlyphs Basic = new("_▄█", '▄', "▌");

    private ChartGlyphs(string ticks, char steady, string partials)
    {
        Ticks = ticks;
        Steady = steady;
        Partials = partials;
    }

    /// <summary>The heights of a sparkline, lowest first; the last is the full cell.</summary>
    public string Ticks { get; }

    /// <summary>The character of a sparkline whose values are all equal and not zero.</summary>
    public char Steady { get; }

    /// <summary>The partial cells of a bar, smallest first: a cell has one part more than there are partial cells.</summary>
    public string Partials { get; }

    /// <summary>The parts a bar cell is split into.</summary>
    public int CellParts => Partials.Length + 1;

    /// <summary>The characters for standard output: <see cref="Basic"/> in the classic Windows console, else <see cref="Full"/>.</summary>
    /// <param name="environment">The process environment.</param>
    /// <returns>The characters.</returns>
    public static ChartGlyphs For(CliEnvironment environment) => IsClassicConsole(environment) ? Basic : Full;

    /// <summary>
    /// Whether standard output looks like the classic Windows console: Windows, a terminal rather than a file or a
    /// pipe, and none of the variables that other terminals set (<see cref="WindowsTerminalVariable"/>,
    /// <see cref="TerminalProgramVariable"/>, <see cref="TerminalTypeVariable"/>).
    /// </summary>
    /// <param name="environment">The process environment.</param>
    /// <returns><see langword="true"/> for the classic console.</returns>
    /// <remarks>
    /// A terminal that sets none of the variables gets <see cref="Basic"/> too, which is still readable; output to a file
    /// or a pipe always gets <see cref="Full"/>, because whatever reads it chooses its own font.
    /// </remarks>
    public static bool IsClassicConsole(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.Platform == OSPlatform.Windows
            && !environment.IsOutputRedirected
            && environment.Get(WindowsTerminalVariable) is null
            && environment.Get(TerminalProgramVariable) is null
            && environment.Get(TerminalTypeVariable) is null;
    }
}
