namespace Kyberware.Cli.Watch;

/// <summary>What the panel shows at a moment, before it is laid out (<see cref="WatchPanel.Render"/>).</summary>
/// <param name="Title">The title on the top line: the CLI version and the workspace.</param>
/// <param name="Right">The right of the top line: the local time of the last event, with <c>paused</c> while paused.</param>
/// <param name="Subtitle">The window and the filters.</param>
/// <param name="Metrics">The four numbers, in order: clicks, installs, attributed, conversions.</param>
/// <param name="Rows">The rows of the background reads, in order: webhooks, abuse, domains.</param>
/// <param name="Deliveries">The newest deliveries, or <see langword="null"/> when the latest deliveries read did not succeed.</param>
/// <param name="Notice">The notice, or <see langword="null"/>.</param>
/// <param name="Footer">The left of the bottom line: the keys and the interval, or the paused text.</param>
/// <param name="Server">The right of the bottom line: the server.</param>
internal sealed record WatchView(
    string Title,
    string Right,
    string Subtitle,
    IReadOnlyList<MetricView> Metrics,
    IReadOnlyList<RowView> Rows,
    IReadOnlyList<DeliveryLineView>? Deliveries,
    WatchNotice? Notice,
    string Footer,
    string Server);
