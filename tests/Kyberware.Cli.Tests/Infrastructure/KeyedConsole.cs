using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// A Spectre console that writes through an inner console and reads its keys from a script, so a
/// test can drive a real Spectre prompt and read what it wrote.
/// </summary>
internal sealed class KeyedConsole : IAnsiConsole
{
    private readonly IAnsiConsole _inner;

    private readonly ScriptedInput _input;

    /// <summary>Creates the console.</summary>
    /// <param name="inner">The console that renders the output.</param>
    /// <param name="typed">The keys to press, in order; <c>\r</c> presses Enter.</param>
    public KeyedConsole(IAnsiConsole inner, string typed)
    {
        _inner = inner;
        _input = new ScriptedInput(typed);
    }

    public Profile Profile => _inner.Profile;

    public IAnsiConsoleCursor Cursor => _inner.Cursor;

    public IAnsiConsoleInput Input => _input;

    public IExclusivityMode ExclusivityMode => _inner.ExclusivityMode;

    public RenderPipeline Pipeline => _inner.Pipeline;

    public void Clear(bool home) => _inner.Clear(home);

    public void Write(IRenderable renderable) => _inner.Write(renderable);

    public void WriteAnsi(Action<AnsiWriter> action) => _inner.WriteAnsi(action);

    /// <summary>Hands out the scripted keys and fails once they run out, so a prompt cannot wait forever.</summary>
    private sealed class ScriptedInput : IAnsiConsoleInput
    {
        private readonly Queue<ConsoleKeyInfo> _keys = new();

        public ScriptedInput(string typed)
        {
            foreach (char c in typed)
            {
                ConsoleKey key = c == '\r' ? ConsoleKey.Enter : ConsoleKey.A;
                _keys.Enqueue(new ConsoleKeyInfo(c, key, shift: false, alt: false, control: false));
            }
        }

        public bool IsKeyAvailable() => _keys.Count > 0;

        public ConsoleKeyInfo? ReadKey(bool intercept) =>
            _keys.Count > 0 ? _keys.Dequeue() : throw new InvalidOperationException("The script has no more keys.");

        public Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken) =>
            Task.FromResult(ReadKey(intercept));
    }
}
