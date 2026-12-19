using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The document <c>kyberware stats quality</c> writes in JSON and YAML: <c>{"from", "to", "filters", "installs",
/// "quality"}</c>. The period is always counted exactly.
/// </summary>
internal sealed record StatsQualityReport
{
    /// <summary>The start of the period, in UTC.</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The end of the period (exclusive), in UTC.</summary>
    public required DateTimeOffset To { get; init; }

    /// <summary>The filters as sent.</summary>
    public required StatsFilters Filters { get; init; }

    /// <summary>The installs counted: matched with certainty, estimated and not matched together.</summary>
    public required long Installs { get; init; }

    /// <summary>The attribution quality, as the server sent it.</summary>
    public required AttributionQualityResponse Quality { get; init; }
}
