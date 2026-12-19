namespace Kyberware.Cli.Watch;

/// <summary>How a session of <c>kyberware watch</c> ended without a failure (<see cref="WatchSession.RunAsync"/>).</summary>
internal enum WatchEnd
{
    /// <summary>The user pressed q, Q or Escape.</summary>
    Quit,

    /// <summary>The time of <c>--stop-after</c> was reached.</summary>
    StopAfter,
}
