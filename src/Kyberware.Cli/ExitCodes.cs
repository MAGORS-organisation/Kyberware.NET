namespace Kyberware.Cli;

/// <summary>
/// Process exit codes. Scripts depend on these values, so they never change meaning.
/// </summary>
internal static class ExitCodes
{
    /// <summary>The command did what it was asked.</summary>
    internal const int Success = 0;

    /// <summary>The server or the network failed.</summary>
    internal const int ServerError = 1;

    /// <summary>The command line was not valid.</summary>
    internal const int Usage = 2;

    /// <summary>The requested resource does not exist.</summary>
    internal const int NotFound = 3;

    /// <summary>The credentials are missing, expired or lack the required role.</summary>
    internal const int Unauthorized = 4;

    /// <summary>The server rejected the data as invalid or conflicting.</summary>
    internal const int InvalidData = 5;

    /// <summary>The user cancelled the command, for example with Ctrl+C (128 + SIGINT).</summary>
    internal const int Cancelled = 130;
}
