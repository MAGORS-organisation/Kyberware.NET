namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>A clock that a test moves, for changes that are due after days.</summary>
/// <remarks>Only the time of day is moved. Timers keep their real speed.</remarks>
/// <param name="now">The first instant.</param>
public sealed class MovableClock(DateTimeOffset now) : TimeProvider
{
    /// <summary>What every host with this clock reads as the current instant.</summary>
    public DateTimeOffset Now { get; set; } = now;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}
