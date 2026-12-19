namespace Kyberware.Cli.Watch;

/// <summary>A message from the pump of a connection to the loop of <see cref="WatchSession"/>.</summary>
/// <param name="Connection">The number of the connection (<see cref="StreamConnection.Number"/>); signals of an abandoned connection are dropped.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Event">The event of a <see cref="StreamSignalKind.Event"/>; <see langword="null"/> otherwise.</param>
/// <param name="Error">The failure of a <see cref="StreamSignalKind.Failed"/>; <see langword="null"/> otherwise.</param>
/// <param name="EventsSeen">The events the connection delivered so far, this one included.</param>
/// <param name="At">When the pump saw it, by the session's clock.</param>
internal sealed record StreamSignal(
    int Connection,
    StreamSignalKind Kind,
    StreamEvent? Event,
    Exception? Error,
    int EventsSeen,
    DateTimeOffset At);
