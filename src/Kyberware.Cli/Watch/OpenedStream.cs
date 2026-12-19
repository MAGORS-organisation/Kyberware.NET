namespace Kyberware.Cli.Watch;

/// <summary>A connection of the live stream that <see cref="StreamOpener.OpenAsync"/> opened.</summary>
/// <param name="Connection">The connection, which the caller disposes.</param>
/// <param name="Skew">The clock difference to use for the next connection: the server's clock minus the local one.</param>
internal sealed record OpenedStream(StreamConnection Connection, TimeSpan Skew);
