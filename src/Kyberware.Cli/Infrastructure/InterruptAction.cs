namespace Kyberware.Cli.Infrastructure;

/// <summary>What the process does with one Ctrl+C or termination signal, as <see cref="InterruptGate.Signal"/> decides.</summary>
internal enum InterruptAction
{
    /// <summary>Keep running: an external editor owns the terminal and receives the key itself.</summary>
    Ignore,

    /// <summary>Cancel the running command, which then ends with exit code 130.</summary>
    Cancel,

    /// <summary>Let the signal end the process at once: the command was already asked to cancel.</summary>
    Terminate,
}
