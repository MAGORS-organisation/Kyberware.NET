using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// One record of the feed of <c>kyberware watch</c>: the numbers of a stream event and the latest background counts,
/// with the same fields in JSON, YAML and CSV. Serialized with the wire format (snake_case, absent values left out).
/// </summary>
internal sealed record WatchRecord
{
    /// <summary>The CSV header: the fields in their order.</summary>
    private static readonly string[] Header =
    [
        "received_at",
        "changed",
        "window_seconds",
        "clicks",
        "installs",
        "attributed",
        "conversions",
        "conversion_rate",
        "active_webhooks",
        "deliveries_read",
        "deliveries_delivered",
        "deliveries_retrying",
        "deliveries_waiting",
        "deliveries_failed",
        "deliveries_given_up",
        "new_abuse_reports",
    ];

    /// <summary>When the CLI received the event, in UTC.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary><see langword="true"/> for a snapshot (sent first and whenever a number moved), <see langword="false"/> for a heartbeat.</summary>
    public required bool Changed { get; init; }

    /// <summary>The moving window, in seconds.</summary>
    public required int WindowSeconds { get; init; }

    /// <summary>The clicks of the latest snapshot.</summary>
    public required long Clicks { get; init; }

    /// <summary>The installs of the latest snapshot.</summary>
    public required long Installs { get; init; }

    /// <summary>The attributed installs of the latest snapshot.</summary>
    public required long Attributed { get; init; }

    /// <summary>The conversions of the latest snapshot.</summary>
    public required long Conversions { get; init; }

    /// <summary>The conversions per click of the latest snapshot, as the server sent it (4 decimals).</summary>
    public required decimal ConversionRate { get; init; }

    /// <summary>The active webhooks of the latest webhooks list, or <see langword="null"/> when it was not read.</summary>
    public int? ActiveWebhooks { get; init; }

    /// <summary>The deliveries the API returned (at most 100), or <see langword="null"/> when they were not read.</summary>
    public int? DeliveriesRead { get; init; }

    /// <summary>The delivered deliveries of active webhooks, or <see langword="null"/>.</summary>
    public int? DeliveriesDelivered { get; init; }

    /// <summary>The retrying deliveries of active webhooks, or <see langword="null"/>.</summary>
    public int? DeliveriesRetrying { get; init; }

    /// <summary>The waiting deliveries of active webhooks, or <see langword="null"/>.</summary>
    public int? DeliveriesWaiting { get; init; }

    /// <summary>The failed deliveries of active webhooks, or <see langword="null"/>.</summary>
    public int? DeliveriesFailed { get; init; }

    /// <summary>The given-up deliveries of active webhooks, or <see langword="null"/>.</summary>
    public int? DeliveriesGivenUp { get; init; }

    /// <summary>The new abuse reports returned (200 means 200 or more), or <see langword="null"/> when they were not read.</summary>
    public int? NewAbuseReports { get; init; }

    /// <summary>The CSV header: the fields in their order.</summary>
    public static IReadOnlyList<string> CsvHeader => Header;

    /// <summary>
    /// The record for an event the state just applied: its numbers and the latest background values, absent when not
    /// read yet, not visible or failed.
    /// </summary>
    /// <param name="streamEvent">The event, a snapshot or a heartbeat.</param>
    /// <param name="receivedAt">When it arrived.</param>
    /// <param name="state">The state, with the event applied.</param>
    /// <param name="settings">The settings of the session.</param>
    /// <returns>The record.</returns>
    public static WatchRecord From(StreamEvent streamEvent, DateTimeOffset receivedAt, WatchState state, WatchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);

        FunnelSummary numbers = state.Latest ?? streamEvent.Summary ?? new FunnelSummary(0, 0, 0, 0, 0m);
        HashSet<Guid>? active = state.Webhooks is { State: ReadoutState.Read, Value: { } listed }
            ? new HashSet<Guid>(listed.Where(webhook => webhook.IsActive).Select(webhook => webhook.Id))
            : null;
        DeliveryCounts? counts = active is not null && state.Deliveries is { State: ReadoutState.Read, Value: { } returned }
            ? DeliveryCounts.Of(returned, active)
            : null;
        int? abuse = state.AbuseReports is { State: ReadoutState.Read, Value: { } reports } ? reports.Count : null;

        return new WatchRecord
        {
            ReceivedAt = receivedAt.ToUniversalTime(),
            Changed = streamEvent.Kind == StreamEventKind.Snapshot,
            WindowSeconds = (int)settings.Window.TotalSeconds,
            Clicks = numbers.Clicks,
            Installs = numbers.Installs,
            Attributed = numbers.Attributed,
            Conversions = numbers.Conversions,
            ConversionRate = numbers.ConversionRate,
            ActiveWebhooks = active?.Count,
            DeliveriesRead = counts?.Read,
            DeliveriesDelivered = counts?.Delivered,
            DeliveriesRetrying = counts?.Retrying,
            DeliveriesWaiting = counts?.Waiting,
            DeliveriesFailed = counts?.Failed,
            DeliveriesGivenUp = counts?.GivenUp,
            NewAbuseReports = abuse,
        };
    }

    /// <summary>
    /// The CSV fields in the order of <see cref="CsvHeader"/>: the time in ISO 8601 round-trip form, booleans as
    /// <c>true</c> and <c>false</c>, numbers invariant, absent values empty.
    /// </summary>
    /// <returns>The fields; <see langword="null"/> for an absent value.</returns>
    public IReadOnlyList<string?> CsvFields() =>
    [
        DisplayFormat.Iso(ReceivedAt),
        Changed ? "true" : "false",
        Number(WindowSeconds),
        Number(Clicks),
        Number(Installs),
        Number(Attributed),
        Number(Conversions),
        ConversionRate.ToString(CultureInfo.InvariantCulture),
        Number(ActiveWebhooks),
        Number(DeliveriesRead),
        Number(DeliveriesDelivered),
        Number(DeliveriesRetrying),
        Number(DeliveriesWaiting),
        Number(DeliveriesFailed),
        Number(DeliveriesGivenUp),
        Number(NewAbuseReports),
    ];

    /// <summary>A whole number, invariant; <see langword="null"/> stays absent.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    private static string? Number(long? value) => value?.ToString(CultureInfo.InvariantCulture);
}
