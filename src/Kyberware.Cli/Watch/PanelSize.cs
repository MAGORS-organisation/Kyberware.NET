using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Watch;

/// <summary>The size of the terminal the panel is drawn in, in cells.</summary>
/// <param name="Width">The columns.</param>
/// <param name="Height">The rows.</param>
internal readonly record struct PanelSize(int Width, int Height)
{
    /// <summary>
    /// The size of a console: the width and height of its profile, read anew on every call so a resize shows. A
    /// width of <see cref="ConsoleFactory.NonTerminalWidth"/> or more marks a writer that is not a terminal, which only
    /// tests reach in panel mode; it gets an endless height.
    /// </summary>
    /// <param name="console">The console over standard output.</param>
    /// <returns>The size.</returns>
    public static PanelSize Of(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);

        int width = console.Profile.Width;
        int height = width >= ConsoleFactory.NonTerminalWidth ? int.MaxValue : console.Profile.Height;
        return new PanelSize(width, height);
    }
}
