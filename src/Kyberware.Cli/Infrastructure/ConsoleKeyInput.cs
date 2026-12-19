namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The key presses of the process's console, read with <see cref="Console.KeyAvailable"/> and
/// <see cref="Console.ReadKey(bool)"/>.
/// </summary>
/// <remarks>
/// On Unix the first check for a key puts the terminal in raw mode until the process ends, so only a command that
/// owns the terminal should read keys.
/// </remarks>
internal sealed class ConsoleKeyInput : IKeyInput
{
    /// <inheritdoc/>
    public bool IsAvailable => !Console.IsInputRedirected;

    /// <inheritdoc/>
    public bool TryReadKey(out ConsoleKeyInfo key)
    {
        key = default;
        if (!IsAvailable)
        {
            return false;
        }

        try
        {
            if (!Console.KeyAvailable)
            {
                return false;
            }

            key = Console.ReadKey(intercept: true);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Standard input stopped being a console, for example after it was redirected meanwhile.
            return false;
        }
    }
}
