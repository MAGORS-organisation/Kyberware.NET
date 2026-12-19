namespace Kyberware.Cli.Overview;

/// <summary>How one read of the workspace overview ended (<see cref="Readout{T}"/>).</summary>
internal enum ReadoutState
{
    /// <summary>The server answered with the data; <see cref="Readout{T}.Value"/> holds it.</summary>
    Read,

    /// <summary>
    /// The server answered 403 (the key may not read it) or 404 (the server does not offer it, for
    /// example an older version); <see cref="Readout{T}.Error"/> holds the answer.
    /// </summary>
    NotVisible,

    /// <summary>
    /// The server answered with another error, such as a 500 or a 429; <see cref="Readout{T}.Error"/>
    /// holds the answer.
    /// </summary>
    Failed,
}
