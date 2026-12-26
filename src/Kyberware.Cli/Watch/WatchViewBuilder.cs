using System.Globalization;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// Builds what the panel shows from the state of the session (<see cref="WatchView"/>): the title, the four numbers,
/// the rows of the background reads in the words of <c>kyberware status</c>, and the recent deliveries.
/// </summary>
/// <remarks>
/// Every value from the server passes <see cref="TerminalText.Reveal"/>, so none can move the cursor or hide text.
/// While the panel is paused the view taken at the key press is shown, marked as paused.
/// </remarks>
internal static class WatchViewBuilder
{
    /// <summary>The most delivery lines the view holds.</summary>
    private const int MaxDeliveryLines = WatchPanel.MaxDeliveries;

    /// <summary>Builds the view.</summary>
    /// <param name="state">The state of the session.</param>
    /// <param name="settings">The settings of the session.</param>
    /// <param name="now">The current instant, which tells today from other days.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The view.</returns>
    public static WatchView Build(WatchState state, WatchSettings settings, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(zone);

        if (state is { Paused: true, Frozen: { } frozen })
        {
            string right = frozen.Right.Length == 0 ? WatchTexts.Paused : WatchTexts.Paused + " " + frozen.Right;
            return frozen with { Right = right, Footer = WatchTexts.PausedFooter };
        }

        FunnelSummary? latest = state.Latest;
        bool stale = !state.Connected;
        MetricView[] metrics =
        [
            Metric(WatchTexts.ClicksLabel, latest?.Clicks, state.Clicks, PanelTone.Clicks, stale),
            Metric(WatchTexts.InstallsLabel, latest?.Installs, state.Installs, PanelTone.Installs, stale),
            Metric(WatchTexts.AttributedLabel, latest?.Attributed, state.Attributed, PanelTone.Installs, stale),
            Metric(WatchTexts.ConversionsLabel, latest?.Conversions, state.Conversions, PanelTone.Clicks, stale),
        ];

        List<RowView> rows = [WebhooksRow(state, settings.CredentialKind), AbuseRow(state, settings.CredentialKind)];
        if (settings.Panel)
        {
            rows.Add(DomainsRow(state, settings.CredentialKind));
        }

        return new WatchView(
            WatchTexts.Title(settings.WorkspaceName),
            state.LastEventAt is DateTimeOffset at ? WatchTexts.LocalTime(at, zone) : string.Empty,
            settings.Subtitle,
            metrics,
            rows,
            DeliveryLines(state, now, zone),
            state.Notice,
            WatchTexts.Footer(settings.Interval),
            settings.ServerName);
    }

    /// <summary>The symbol and tone of a mark: ✓ green, ! yellow, ✗ red, a dim ·.</summary>
    /// <param name="mark">The mark.</param>
    /// <returns>The segment of the mark.</returns>
    internal static PanelSegment MarkSegment(ChecklistMark mark) => mark switch
    {
        ChecklistMark.Done => new PanelSegment(StatusSymbols.Success, PanelTone.Ok),
        ChecklistMark.Attention => new PanelSegment(StatusSymbols.Warning, PanelTone.Attention),
        ChecklistMark.Failed => new PanelSegment(StatusSymbols.Error, PanelTone.Failed),
        _ => new PanelSegment(StatusSymbols.Info, PanelTone.Dim),
    };

    /// <summary>One number of the panel.</summary>
    /// <param name="label">The label.</param>
    /// <param name="value">The number, or <see langword="null"/> before the first snapshot.</param>
    /// <param name="series">Its samples.</param>
    /// <param name="tone">The tone of its sparkline.</param>
    /// <param name="stale">Whether the connection is gone.</param>
    /// <returns>The view of the number.</returns>
    private static MetricView Metric(string label, long? value, MetricSeries series, PanelTone tone, bool stale) =>
        new(label, value is long number ? DisplayFormat.Count(number) : OutputWriter.AbsentValue, series.Samples, tone, stale);

    /// <summary>
    /// The webhooks row: <c>· reading</c> before the webhooks or (with an active webhook) the deliveries were read;
    /// the item of <c>kyberware status</c> when one of them is not visible or failed, or no webhook is active; else the
    /// counts of the deliveries.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <returns>The row.</returns>
    private static RowView WebhooksRow(WatchState state, CredentialKind kind)
    {
        if (state.Webhooks is not { } webhooks)
        {
            return Reading(HealthChecks.WebhooksLabel);
        }

        if (webhooks is not { State: ReadoutState.Read, Value: { } listed })
        {
            return ItemRow(HealthChecks.WebhooksItem(webhooks, null), kind);
        }

        HashSet<Guid> active = [.. listed.Where(webhook => webhook.IsActive).Select(webhook => webhook.Id)];
        if (active.Count == 0)
        {
            return ItemRow(HealthChecks.WebhooksItem(webhooks, null), kind);
        }

        if (state.Deliveries is not { } deliveries)
        {
            return Reading(HealthChecks.WebhooksLabel);
        }

        if (deliveries is not { State: ReadoutState.Read, Value: { } returned })
        {
            return ItemRow(HealthChecks.WebhooksItem(webhooks, deliveries), kind);
        }

        return CountsRow(DeliveryCounts.Of(returned, active));
    }

    /// <summary>The abuse row: <c>· reading</c> before the first read, else the item of <c>kyberware status</c>.</summary>
    /// <param name="state">The state.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <returns>The row.</returns>
    private static RowView AbuseRow(WatchState state, CredentialKind kind) =>
        state.AbuseReports is { } reports ? ItemRow(HealthChecks.AbuseItem(reports), kind) : Reading(HealthChecks.AbuseLabel);

    /// <summary>The domains row: <c>· reading</c> before the first read, else the item of <c>kyberware status</c>.</summary>
    /// <param name="state">The state.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <returns>The row.</returns>
    private static RowView DomainsRow(WatchState state, CredentialKind kind) =>
        state.Domains is { } domains ? ItemRow(HealthChecks.DomainsItem(domains), kind) : Reading(HealthChecks.DomainsLabel);

    /// <summary>A text row that says <c>· reading</c>.</summary>
    /// <param name="label">The label.</param>
    /// <returns>The row.</returns>
    private static RowView Reading(string label) =>
        new(label, [new PanelSegment(StatusSymbols.Info, PanelTone.Dim), new PanelSegment(WatchTexts.Reading, PanelTone.Plain)], IsText: true);

    /// <summary>A text row with the mark and text of a <c>kyberware status</c> item, worded for the credential.</summary>
    /// <param name="item">The item as built for an API key.</param>
    /// <param name="kind">The credential of the session.</param>
    /// <returns>The row.</returns>
    private static RowView ItemRow(StatusItem item, CredentialKind kind)
    {
        StatusItem worded = StatusItemWording.ForCredential(item, kind);
        return new RowView(
            worded.Label,
            [MarkSegment(StatusItemView.MarkOf(worded.State)), new PanelSegment(TerminalText.Reveal(worded.Summary), PanelTone.Plain)],
            IsText: true);
    }

    /// <summary>
    /// The webhooks row with the counts: delivered, retrying and given up always; waiting and failed only above zero;
    /// then the note when older deliveries may exist. A unit with a count of zero is dim as a whole.
    /// </summary>
    /// <param name="counts">The counts.</param>
    /// <returns>The row.</returns>
    private static RowView CountsRow(DeliveryCounts counts)
    {
        List<PanelSegment> segments = [];
        AddUnit(segments, StatusSymbols.Success, PanelTone.Ok, counts.Delivered, WatchTexts.Delivered, optional: false);
        AddUnit(segments, StatusSymbols.Warning, PanelTone.Attention, counts.Retrying, WatchTexts.Retrying, optional: false);
        AddUnit(segments, StatusSymbols.Error, PanelTone.Failed, counts.GivenUp, WatchTexts.GivenUp, optional: false);
        if (counts.Waiting > 0)
        {
            AddUnit(segments, StatusSymbols.Info, PanelTone.Dim, counts.Waiting, WatchTexts.Waiting, optional: true);
        }

        if (counts.Failed > 0)
        {
            AddUnit(segments, StatusSymbols.Error, PanelTone.Failed, counts.Failed, WatchTexts.Failed, optional: true);
        }

        if (counts.Read == WebhookApi.NewestDeliveries)
        {
            segments.Add(new PanelSegment(RowView.Separator, PanelTone.Plain, Optional: true));
            segments.Add(new PanelSegment(WatchTexts.NewestNote, PanelTone.Dim, Optional: true));
        }

        return new RowView(HealthChecks.WebhooksLabel, segments, IsText: false);
    }

    /// <summary>Adds a unit such as <c>✓ 96 delivered</c>, with a separator before it unless it is the first.</summary>
    /// <param name="segments">The segments of the row.</param>
    /// <param name="symbol">The symbol.</param>
    /// <param name="tone">The tone of the symbol when the count is above zero.</param>
    /// <param name="count">The count.</param>
    /// <param name="word">The word after the count.</param>
    /// <param name="optional">Whether the unit is left out when the row would not fit.</param>
    private static void AddUnit(List<PanelSegment> segments, string symbol, PanelTone tone, int count, string word, bool optional)
    {
        if (segments.Count > 0)
        {
            segments.Add(new PanelSegment(RowView.Separator, PanelTone.Plain, optional));
        }

        bool zero = count == 0;
        segments.Add(new PanelSegment(symbol, zero ? PanelTone.Dim : tone, optional));
        segments.Add(new PanelSegment(" " + DisplayFormat.Count(count) + " " + word, zero ? PanelTone.Dim : PanelTone.Plain, optional));
    }

    /// <summary>
    /// The newest deliveries as returned (newest first), at most <see cref="WatchPanel.MaxDeliveries"/>; the host of
    /// each line only when the lines belong to more than one webhook.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The lines, or <see langword="null"/> when the latest deliveries read did not succeed.</returns>
    private static List<DeliveryLineView>? DeliveryLines(WatchState state, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (state.Deliveries is not { State: ReadoutState.Read, Value: { } returned })
        {
            return null;
        }

        Dictionary<Guid, WebhookResponse> webhooks = state.Webhooks is { State: ReadoutState.Read, Value: { } listed }
            ? listed.GroupBy(webhook => webhook.Id).ToDictionary(group => group.Key, group => group.First())
            : new Dictionary<Guid, WebhookResponse>();
        WebhookDeliveryResponse[] shown = [.. returned.Take(MaxDeliveryLines)];
        bool several = shown.Select(delivery => delivery.SubscriptionId).Distinct().Skip(1).Any();
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        List<DeliveryLineView> lines = [];
        foreach (WebhookDeliveryResponse delivery in shown)
        {
            string word = DeliveryState.Word(delivery);
            string? host = null;
            if (several)
            {
                host = webhooks.TryGetValue(delivery.SubscriptionId, out WebhookResponse? webhook)
                    ? WebhookDisplay.Host(webhook.Url)
                    : ShortId.Of(delivery.SubscriptionId);
            }

            lines.Add(new DeliveryLineView(
                Time(delivery.CreatedAt, today, zone),
                MarkOf(word),
                delivery.ResponseCode is int code ? code.ToString(CultureInfo.InvariantCulture) : OutputWriter.AbsentValue,
                TerminalText.Reveal(delivery.EventType),
                host,
                Detail(word, delivery.NextAttemptAt, today, zone)));
        }

        return lines;
    }

    /// <summary>The mark of a delivery's state word: ✓ delivered, ! retrying, ✗ failed or given up, · anything else.</summary>
    /// <param name="word">The word of <see cref="DeliveryState.Word"/>.</param>
    /// <returns>The mark.</returns>
    private static ChecklistMark MarkOf(string word) => word switch
    {
        WatchTexts.Delivered => ChecklistMark.Done,
        WatchTexts.Retrying => ChecklistMark.Attention,
        WatchTexts.Failed or WatchTexts.GivenUp => ChecklistMark.Failed,
        _ => ChecklistMark.Open,
    };

    /// <summary>
    /// The detail of a delivery line: the next try of a retrying delivery (or <c>retrying</c> without one), the word of
    /// any other state but delivered, which has none.
    /// </summary>
    /// <param name="word">The word of <see cref="DeliveryState.Word"/>.</param>
    /// <param name="nextAttemptAt">When the next attempt is due, or <see langword="null"/>.</param>
    /// <param name="today">The local date of now.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The detail, or <see langword="null"/>.</returns>
    private static string? Detail(string word, DateTimeOffset? nextAttemptAt, DateOnly today, TimeZoneInfo zone) => word switch
    {
        WatchTexts.Delivered => null,
        WatchTexts.Retrying when nextAttemptAt is DateTimeOffset next => WatchTexts.NextTryPrefix + Time(next, today, zone),
        _ => word,
    };

    /// <summary>A time of a delivery line: <c>HH:mm:ss</c> when its local date is today, else <c>yyyy-MM-dd HH:mm</c>.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="today">The local date of now.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The time.</returns>
    private static string Time(DateTimeOffset instant, DateOnly today, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime) == today
            ? WatchTexts.LocalTime(instant, zone)
            : DisplayFormat.Timestamp(instant, zone);
}
