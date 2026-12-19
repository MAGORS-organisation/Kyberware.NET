namespace Kyberware.Cli.Watch;

/// <summary>What the pump of a connection tells the loop of <see cref="WatchSession"/> (<see cref="StreamSignal"/>).</summary>
internal enum StreamSignalKind
{
    /// <summary>An event arrived.</summary>
    Event,

    /// <summary>The body ended cleanly.</summary>
    Ended,

    /// <summary>Reading the body failed; <see cref="StreamSignal.Error"/> says how.</summary>
    Failed,
}
