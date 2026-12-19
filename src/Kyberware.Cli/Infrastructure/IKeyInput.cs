namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Reads single key presses without echo, for a command that reacts to keys while it runs, such as <c>q</c> in
/// <c>kyberware watch</c>. Tests script the keys.
/// </summary>
internal interface IKeyInput
{
    /// <summary>Whether keys can be read: standard input is a console, not redirected.</summary>
    bool IsAvailable { get; }

    /// <summary>Reads a key that was already pressed, without echo; never waits for one.</summary>
    /// <param name="key">The key, or the default value when none was waiting.</param>
    /// <returns><see langword="true"/> when a key was waiting; <see langword="false"/> when none was.</returns>
    bool TryReadKey(out ConsoleKeyInfo key);
}
