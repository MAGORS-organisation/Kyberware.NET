using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>The breakdown of a counted period: the rows of every part, merged and ranked.</summary>
/// <param name="Dimension">The API name of the dimension.</param>
/// <param name="Rows">Every row, merged by key and ranked (<see cref="StatsMerge.Breakdown"/>).</param>
/// <param name="Complete">
/// Whether the rows are surely all there are: every part returned fewer rows than
/// <see cref="StatsReader.BreakdownFetchLimit"/> and, where the totals of the parts are known, each part's rows
/// add up to at least its clicks. A server whose operator set a lower row cap cuts the rows silently.
/// </param>
internal sealed record StatsBreakdown(string Dimension, IReadOnlyList<BreakdownRow> Rows, bool Complete);
