namespace Kyberware.Cli.Watch;

/// <summary>One number of the panel with its sparkline.</summary>
/// <param name="Label">The label, for example <c>Clicks</c>.</param>
/// <param name="Value">The number (<c>1,204</c>), or <c>-</c> before a number exists.</param>
/// <param name="Samples">The samples of the sparkline, oldest first.</param>
/// <param name="SparklineTone">The tone of the sparkline.</param>
/// <param name="Stale">Whether the number is from a connection that is gone, which dims it and its sparkline.</param>
internal sealed record MetricView(string Label, string Value, IReadOnlyList<long> Samples, PanelTone SparklineTone, bool Stale);
