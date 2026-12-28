using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kyberware.Cli.Output;

/// <summary>Standard output or standard error: a console whose writes can fail, for example because the disk is full.</summary>
/// <param name="console">The console.</param>
/// <param name="failed">What a failed write does.</param>
internal sealed class StandardStream(IAnsiConsole console, Action<IOException> failed) : IAnsiConsole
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
