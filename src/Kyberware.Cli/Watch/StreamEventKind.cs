namespace Kyberware.Cli.Watch;

/// <summary>The kinds of events on the live statistics stream (<see cref="AnalyticsEventReader"/>).</summary>
internal enum StreamEventKind
{
    /// <summary>
    /// <c>event: snapshot</c>: the numbers of the moving window, sent first on every connection and whenever one of
    /// them changed.
    /// </summary>
    Snapshot,

    /// <summary><c>event: heartbeat</c> with empty data: the server counted again and nothing changed.</summary>
    Heartbeat,

    /// <summary>Any other event type, or an event without one: ignored, but a sign that the connection lives.</summary>
    Other,
}
