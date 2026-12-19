using Kyberware.Cli.Overview;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// What the session knows at a moment: the latest numbers and their samples, the latest result of each background
/// read, the notice and the pause. Owned by the loop of <see cref="WatchSession"/> and never touched by another
/// thread; <see cref="Version"/> grows with every change, so the panel draws only when something changed.
/// </summary>
internal sealed class WatchState
{
    /// <summary>The latest numbers, or <see langword="null"/> before the first snapshot.</summary>
    public FunnelSummary? Latest { get; private set; }

    /// <summary>When the last snapshot or heartbeat arrived, or <see langword="null"/> before the first.</summary>
    public DateTimeOffset? LastEventAt { get; private set; }

    /// <summary>Whether a connection is open; while it is not, the numbers stay but are shown as stale.</summary>
    public bool Connected { get; private set; } = true;

    /// <summary>The samples of the clicks.</summary>
    public MetricSeries Clicks { get; } = new();

    /// <summary>The samples of the installs.</summary>
    public MetricSeries Installs { get; } = new();

    /// <summary>The samples of the attributed installs.</summary>
    public MetricSeries Attributed { get; } = new();

    /// <summary>The samples of the conversions.</summary>
    public MetricSeries Conversions { get; } = new();

    /// <summary>The latest webhooks read, or <see langword="null"/> before the first.</summary>
    public Readout<IReadOnlyList<WebhookResponse>>? Webhooks { get; private set; }

    /// <summary>
    /// The latest deliveries read, or <see langword="null"/> before the first and after a webhooks list without an
    /// active webhook (no deliveries are read then).
    /// </summary>
    public Readout<IReadOnlyList<WebhookDeliveryResponse>>? Deliveries { get; private set; }

    /// <summary>The latest new abuse reports read, or <see langword="null"/> before the first.</summary>
    public Readout<IReadOnlyList<AbuseReportDetailResponse>>? AbuseReports { get; private set; }

    /// <summary>The latest domains read, or <see langword="null"/> before the first (and always in the feed).</summary>
    public Readout<IReadOnlyList<DomainResponse>>? Domains { get; private set; }

    /// <summary>The notice the panel shows, or <see langword="null"/>.</summary>
    public WatchNotice? Notice { get; private set; }

    /// <summary>Whether the panel is paused: it shows <see cref="Frozen"/> while the data goes on.</summary>
    public bool Paused { get; private set; }

    /// <summary>The view taken when the panel was paused, or <see langword="null"/> while it is live.</summary>
    public WatchView? Frozen { get; private set; }

    /// <summary>Grows by one with every change.</summary>
    public long Version { get; private set; }

    /// <summary>
    /// Applies a stream event: a snapshot brings new numbers and a heartbeat repeats the last ones, and either adds
    /// one sample to every series; any other event changes nothing.
    /// </summary>
    /// <param name="streamEvent">The event.</param>
    /// <param name="at">When it arrived.</param>
    public void ApplyEvent(StreamEvent streamEvent, DateTimeOffset at)
    {
        FunnelSummary numbers;
        switch (streamEvent.Kind)
        {
            case StreamEventKind.Snapshot when streamEvent.Summary is { } summary:
                numbers = summary;
                Latest = summary;
                break;
            case StreamEventKind.Heartbeat when Latest is { } last:
                numbers = last;
                break;
            default:
                return;
        }

        LastEventAt = at;
        Clicks.Add(numbers.Clicks);
        Installs.Add(numbers.Installs);
        Attributed.Add(numbers.Attributed);
        Conversions.Add(numbers.Conversions);
        Version++;
    }

    /// <summary>Records whether a connection is open.</summary>
    /// <param name="connected">Whether one is.</param>
    public void SetConnected(bool connected)
    {
        if (Connected != connected)
        {
            Connected = connected;
            Version++;
        }
    }

    /// <summary>Shows a notice, or none.</summary>
    /// <param name="notice">The notice, or <see langword="null"/> to remove it.</param>
    public void SetNotice(WatchNotice? notice)
    {
        if (!Equals(Notice, notice))
        {
            Notice = notice;
            Version++;
        }
    }

    /// <summary>
    /// Applies a webhooks read. A list without an active webhook also forgets the deliveries, which are read only
    /// while an active webhook is listed.
    /// </summary>
    /// <param name="readout">The readout.</param>
    public void ApplyWebhooks(Readout<IReadOnlyList<WebhookResponse>> readout)
    {
        ArgumentNullException.ThrowIfNull(readout);

        Webhooks = readout;
        if (readout is { State: ReadoutState.Read, Value: { } listed } && !listed.Any(webhook => webhook.IsActive))
        {
            Deliveries = null;
        }

        Version++;
    }

    /// <summary>Applies a deliveries read.</summary>
    /// <param name="readout">The readout.</param>
    public void ApplyDeliveries(Readout<IReadOnlyList<WebhookDeliveryResponse>> readout)
    {
        ArgumentNullException.ThrowIfNull(readout);
        Deliveries = readout;
        Version++;
    }

    /// <summary>Applies a read of the new abuse reports.</summary>
    /// <param name="readout">The readout.</param>
    public void ApplyAbuseReports(Readout<IReadOnlyList<AbuseReportDetailResponse>> readout)
    {
        ArgumentNullException.ThrowIfNull(readout);
        AbuseReports = readout;
        Version++;
    }

    /// <summary>Applies a domains read.</summary>
    /// <param name="readout">The readout.</param>
    public void ApplyDomains(Readout<IReadOnlyList<DomainResponse>> readout)
    {
        ArgumentNullException.ThrowIfNull(readout);
        Domains = readout;
        Version++;
    }

    /// <summary>Pauses the panel on the view it shows now, or resumes it.</summary>
    /// <param name="current">The view of the live panel at the key press, kept while paused.</param>
    public void TogglePause(WatchView current)
    {
        ArgumentNullException.ThrowIfNull(current);

        Paused = !Paused;
        Frozen = Paused ? current : null;
        Version++;
    }
}
