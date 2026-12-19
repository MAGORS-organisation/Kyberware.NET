namespace Kyberware.Cli.Output;

/// <summary>
/// The symbols that open a status line. A symbol is always followed by text, so the meaning survives
/// without color and in a screen reader.
/// </summary>
internal static class StatusSymbols
{
    /// <summary>Opens a line that reports success.</summary>
    public const string Success = "✓";

    /// <summary>Opens a line that warns about something the user should look at.</summary>
    public const string Warning = "!";

    /// <summary>Opens a line that reports a failure.</summary>
    public const string Error = "✗";

    /// <summary>Opens a line that carries neutral information.</summary>
    public const string Info = "·";
}
