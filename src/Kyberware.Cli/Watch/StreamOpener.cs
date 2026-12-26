using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Opens a connection of the live statistics stream: <c>GET /api/v1/analytics/stream</c> with <c>from</c>,
/// <c>interval_seconds</c> and the filters, never <c>to</c>, so the server moves the window with its own clock.
/// </summary>
/// <remarks>
/// <para>
/// <c>from</c> is the local clock plus the clock difference minus the window. Without <c>to</c> the server fixes the
/// width <c>serverNow − from</c> when the connection opens, so the two clocks must agree: every answer's <c>Date</c>
/// header measures their difference (<see cref="ClockSkew"/>), and each call calibrates at most once.
/// </para>
/// <para>
/// A 2xx whose difference is too far from the one used is closed before any event is read and the request is made
/// again at once with the measured difference. A client ahead of the server by more than the window gets a 400 with a
/// field error under <c>from</c> instead of a stream; when that answer carried a <c>Date</c> that needs a calibration,
/// the request is made again the same way. The calibrating request is never calibrated again, and neither repeat shows
/// a notice or waits. Every failure is thrown as it is.
/// </para>
/// </remarks>
internal static class StreamOpener
{
    /// <summary>The media type of an event stream, the <c>Accept</c> of the request.</summary>
    public const string EventStreamMediaType = "text/event-stream";

    /// <summary>The query name of the server's poll interval.</summary>
    public const string IntervalSeconds = "interval_seconds";

    /// <summary>The query name of the start of the window.</summary>
    public const string From = "from";

    /// <summary>Opens a connection.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="settings">The window, interval and filters of the session.</param>
    /// <param name="clock">The session's clock.</param>
    /// <param name="skew">The clock difference to use: the server's clock minus the local one.</param>
    /// <param name="number">The number the connection gets.</param>
    /// <param name="cancellationToken">Cancels the request and, through the connection, the reading of its body.</param>
    /// <returns>The connection and the clock difference for the next one.</returns>
    /// <exception cref="KyberwareApiException">The server answered with a status outside 2xx.</exception>
    /// <exception cref="CliException">
    /// No answer, a redirect, the token source failed, or the answer is not an event stream (E5).
    /// </exception>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The answer belongs to the returned connection, which disposes it; it is disposed here otherwise.")]
    public static async Task<OpenedStream> OpenAsync(
        KyberwareApiClient api,
        WatchSettings settings,
        TimeProvider clock,
        TimeSpan skew,
        int number,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(clock);

        TimeSpan used = skew;
        bool calibrated = false;
        while (true)
        {
            ApiDownload download;
            try
            {
                download = await ApiDownload.GetAsync(
                    api,
                    AnalyticsApi.Stream,
                    Query(settings, clock.GetUtcNow() + used),
                    EventStreamMediaType,
                    cancellationToken);
            }
            catch (KyberwareApiException ex) when (!calibrated && StreamErrors.IsFromError(ex)
                && ClockSkew.Measure(ex.ServerDate, clock.GetUtcNow()) is TimeSpan measured
                && ClockSkew.NeedsCalibration(used, measured, settings.Window))
            {
                used = measured;
                calibrated = true;
                continue;
            }

            DateTimeOffset arrived = clock.GetUtcNow();
            if (!IsEventStream(download.MediaType))
            {
                string? mediaType = download.MediaType;
                await download.DisposeAsync();
                throw new CliException(
                    WatchTexts.NotEventStream(mediaType),
                    ExitCodes.ServerError,
                    KyberwareApiClient.ServerAddressHint);
            }

            TimeSpan? difference = ClockSkew.Measure(download.ServerDate, arrived);
            if (!calibrated && ClockSkew.NeedsCalibration(used, difference, settings.Window))
            {
                await download.DisposeAsync();
                used = difference.GetValueOrDefault();
                calibrated = true;
                continue;
            }

            return new OpenedStream(new StreamConnection(download, number, arrived, cancellationToken), difference ?? used);
        }
    }

    /// <summary>
    /// The query of a connection: <c>from</c> (the start of the window by the server's clock, UTC to the second),
    /// <c>interval_seconds</c>, then the filters (<see cref="AnalyticsFilter.ToQuery"/> without a window); never <c>to</c>.
    /// </summary>
    /// <param name="settings">The window, interval and filters.</param>
    /// <param name="serverNow">The server's time now, as the local clock and the clock difference say.</param>
    /// <returns>The query.</returns>
    internal static Dictionary<string, string?> Query(WatchSettings settings, DateTimeOffset serverNow)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [From] = TimeWindow.Wire(serverNow - settings.Window),
            [IntervalSeconds] = ((long)settings.Interval.TotalSeconds).ToString(CultureInfo.InvariantCulture),
        };
        foreach (KeyValuePair<string, string?> parameter in settings.Filter.ToQuery(null))
        {
            query[parameter.Key] = parameter.Value;
        }

        return query;
    }

    /// <summary>Whether a media type is <c>text/event-stream</c>, ignoring case.</summary>
    /// <param name="mediaType">The media type without parameters, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> for an event stream.</returns>
    private static bool IsEventStream(string? mediaType) =>
        string.Equals(mediaType?.Trim(), EventStreamMediaType, StringComparison.OrdinalIgnoreCase);
}
