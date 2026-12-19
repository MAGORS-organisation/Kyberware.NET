namespace Kyberware.Cli.Commands.Watch;

/// <summary>The durations of <c>kyberware watch</c> as read from its options (<see cref="WatchOptions.Read"/>).</summary>
/// <param name="Window">The length of the moving window the numbers count (<c>--last</c>), 1 minute to 24 hours.</param>
/// <param name="Interval">How often the server counts again (<c>--interval</c>), a whole number of seconds from 2 to 60.</param>
/// <param name="StopAfter">How long the command runs before it stops by itself (<c>--stop-after</c>), or <see langword="null"/>.</param>
internal sealed record WatchChoices(TimeSpan Window, TimeSpan Interval, TimeSpan? StopAfter);
