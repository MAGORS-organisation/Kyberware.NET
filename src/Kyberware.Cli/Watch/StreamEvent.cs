using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Watch;

/// <summary>One event of the live statistics stream, as <see cref="AnalyticsEventReader"/> read it.</summary>
/// <param name="Kind">What the event is.</param>
/// <param name="Summary">The numbers of a <see cref="StreamEventKind.Snapshot"/>; <see langword="null"/> for every other kind.</param>
internal readonly record struct StreamEvent(StreamEventKind Kind, FunnelSummary? Summary);
