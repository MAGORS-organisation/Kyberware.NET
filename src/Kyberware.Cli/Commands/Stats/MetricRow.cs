namespace Kyberware.Cli.Commands.Stats;

/// <summary>One row of the CSV of <c>kyberware stats summary</c>: a metric with its total and the total of the comparison period.</summary>
/// <param name="Metric">The metric: <c>clicks</c>, <c>installs</c>, <c>attributed</c>, <c>conversions</c> or <c>conversion_rate</c>.</param>
/// <param name="Total">The total of the period, invariant, a rate as a decimal.</param>
/// <param name="Previous">The total of the comparison period, invariant.</param>
internal sealed record MetricRow(string Metric, string Total, string Previous);
