namespace Kyberware.Cli.Watch;

/// <summary>
/// The difference between the server's clock and the local one, measured from the <c>Date</c> header of the stream
/// answers. The stream's moving window starts at a <c>from</c> the CLI computes, so a skewed local clock would change
/// its width: a client 30 seconds behind would ask a 1-minute window for 90 seconds.
/// </summary>
internal static class ClockSkew
{
    /// <summary>The smallest difference that counts as a skew.</summary>
    private static readonly TimeSpan MinTolerance = TimeSpan.FromSeconds(2);

    /// <summary>The share of the window that counts as no skew at all: one thirtieth.</summary>
    private const int ToleranceShare = 30;

    /// <summary>The server's clock minus the local one when an answer arrived.</summary>
    /// <param name="serverDate">The answer's <c>Date</c> header, or <see langword="null"/> when it had none.</param>
    /// <param name="localNow">The local clock when the answer arrived.</param>
    /// <returns>The difference, or <see langword="null"/> without a date.</returns>
    public static TimeSpan? Measure(DateTimeOffset? serverDate, DateTimeOffset localNow) =>
        serverDate is DateTimeOffset date ? date - localNow : null;

    /// <summary>The difference that is not worth a calibration: 2 seconds, or a thirtieth of the window when that is more.</summary>
    /// <param name="window">The moving window.</param>
    /// <returns>The tolerance.</returns>
    public static TimeSpan Tolerance(TimeSpan window)
    {
        TimeSpan share = window / ToleranceShare;
        return share > MinTolerance ? share : MinTolerance;
    }

    /// <summary>Whether a measured difference is so far from the one used that the window would be wrong.</summary>
    /// <param name="used">The difference the request was made with.</param>
    /// <param name="measured">The difference measured from its answer, or <see langword="null"/> when it carried no date.</param>
    /// <param name="window">The moving window.</param>
    /// <returns><see langword="true"/> when the two differ by more than <see cref="Tolerance"/>, either way.</returns>
    public static bool NeedsCalibration(TimeSpan used, TimeSpan? measured, TimeSpan window) =>
        measured is TimeSpan value && (value - used).Duration() > Tolerance(window);
}
