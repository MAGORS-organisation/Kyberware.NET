using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// Key presses for the commands that read keys (<c>kyberware watch</c>): the test presses keys
/// before the run or from a request callback on another thread, and the command reads them in order.
/// </summary>
/// <remarks>Safe for concurrent use: every member takes the same lock.</remarks>
internal sealed class ScriptedKeys : IKeyInput
{
    /// <summary>Guards <see cref="_waiting"/>.</summary>
    private readonly Lock _gate = new();

    /// <summary>The keys pressed and not read yet, oldest first.</summary>
    private readonly Queue<ConsoleKeyInfo> _waiting = new();

    /// <summary>Whether keys can be read at all, as when standard input is a console; on by default.</summary>
    public bool IsAvailable { get; set; } = true;

    /// <summary>How many pressed keys have not been read yet.</summary>
    public int Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>
    /// Presses a character key: an ASCII letter gets its <see cref="ConsoleKey"/> (<c>q</c> and <c>Q</c>
    /// both <see cref="ConsoleKey.Q"/>), any other character the key 0; no modifier is held.
    /// </summary>
    /// <param name="keyChar">The character the key types.</param>
    public void Press(char keyChar)
    {
        ConsoleKey key = char.IsAsciiLetter(keyChar) ? (ConsoleKey)char.ToUpperInvariant(keyChar) : default;
        Enqueue(new ConsoleKeyInfo(keyChar, key, shift: false, alt: false, control: false));
    }

    /// <summary>
    /// Presses a key by its <see cref="ConsoleKey"/>: Escape types <c>\u001b</c>, Enter <c>\r</c>, any
    /// other key <c>\0</c>; no modifier is held.
    /// </summary>
    /// <param name="key">The key.</param>
    public void Press(ConsoleKey key)
    {
        char keyChar = key switch
        {
            ConsoleKey.Escape => '\u001b',
            ConsoleKey.Enter => '\r',
            _ => '\0',
        };
        Enqueue(new ConsoleKeyInfo(keyChar, key, shift: false, alt: false, control: false));
    }

    /// <summary>Reads the oldest pressed key that was not read yet.</summary>
    /// <param name="key">The key, or the default when none was waiting.</param>
    /// <returns><see langword="true"/> when a key was waiting.</returns>
    public bool TryReadKey(out ConsoleKeyInfo key)
    {
        lock (_gate)
        {
            return _waiting.TryDequeue(out key);
        }
    }

    /// <summary>Adds a pressed key behind the others.</summary>
    /// <param name="key">The key.</param>
    private void Enqueue(ConsoleKeyInfo key)
    {
        lock (_gate)
        {
            _waiting.Enqueue(key);
        }
    }
}
