using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Kyberware.Domain.Analytics;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Reads the events of <c>GET /api/v1/analytics/stream</c> with the inbox Server-Sent Events parser: a
/// <c>snapshot</c> carries the <see cref="FunnelSummary"/> of the moving window, a <c>heartbeat</c> says that nothing
/// changed, and any other event (or one without a type) is reported as <see cref="StreamEventKind.Other"/>.
/// </summary>
/// <remarks>
/// <c>id:</c> and <c>retry:</c> fields are ignored (the server sends none). The body is read through
/// <see cref="EventSizeLimit"/>, so an event that never completes ends the reading with E6.
/// </remarks>
internal static class AnalyticsEventReader
{
    /// <summary>The event type of a snapshot.</summary>
    public const string SnapshotType = "snapshot";

    /// <summary>The event type of a heartbeat.</summary>
    public const string HeartbeatType = "heartbeat";

    /// <summary>Reads the events of a body until it ends.</summary>
    /// <param name="body">The body of the stream answer; not owned.</param>
    /// <param name="cancellationToken">Ends the reading with <see cref="OperationCanceledException"/>.</param>
    /// <returns>The events in the order they arrived.</returns>
    /// <exception cref="CliException">A snapshot is not the expected JSON object, or an event is too large (E6).</exception>
    /// <exception cref="IOException">The body broke off.</exception>
    /// <exception cref="HttpRequestException">The body broke off.</exception>
    public static async IAsyncEnumerable<StreamEvent> ReadAsync(
        Stream body,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);

        await using EventSizeLimit limit = new(body);
        SseParser<string> parser = SseParser.Create(limit);
        await foreach (SseItem<string> item in parser.EnumerateAsync(cancellationToken))
        {
            limit.Reset();
            yield return Parse(item.EventType, item.Data);
        }
    }

    /// <summary>Turns one parsed event into a <see cref="StreamEvent"/>.</summary>
    /// <param name="eventType">The event type; <c>message</c> when the event named none.</param>
    /// <param name="data">The data of the event.</param>
    /// <returns>The event.</returns>
    /// <exception cref="CliException">A snapshot whose data is not the expected JSON object (E6).</exception>
    internal static StreamEvent Parse(string eventType, string data)
    {
        if (string.Equals(eventType, SnapshotType, StringComparison.Ordinal))
        {
            return new StreamEvent(StreamEventKind.Snapshot, ReadSummary(data));
        }

        return string.Equals(eventType, HeartbeatType, StringComparison.Ordinal)
            ? new StreamEvent(StreamEventKind.Heartbeat, null)
            : new StreamEvent(StreamEventKind.Other, null);
    }

    /// <summary>Reads the numbers of a snapshot: a JSON object, not <c>null</c>, without a negative count.</summary>
    /// <param name="data">The data of the snapshot.</param>
    /// <returns>The numbers.</returns>
    /// <exception cref="CliException">The data is not such an object (E6).</exception>
    private static FunnelSummary ReadSummary(string data)
    {
        FunnelSummary? summary;
        try
        {
            summary = JsonSerializer.Deserialize<FunnelSummary>(data, KyberwareJson.Default);
        }
        catch (JsonException ex)
        {
            throw StreamErrors.Unreadable(ex);
        }

        if (summary is null || summary.Clicks < 0 || summary.Installs < 0 || summary.Attributed < 0 || summary.Conversions < 0)
        {
            throw StreamErrors.Unreadable();
        }

        return summary;
    }
}
