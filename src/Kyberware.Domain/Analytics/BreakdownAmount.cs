namespace Kyberware.Domain.Analytics;

/// <summary>One row of the query of a breakdown: a key with one of its amounts.</summary>
/// <param name="Key">The value of the dimension.</param>
/// <param name="Clicks">The clicks of the key.</param>
/// <param name="Installs">The installations of the key.</param>
/// <param name="Currency">The currency of the amount, or <see langword="null"/> when the events named no valid one.</param>
/// <param name="Value">The amount, or <see langword="null"/> when the key has none.</param>
/// <param name="AmountCount">How many amounts the key has, also the ones that the query leaves out.</param>
public readonly record struct BreakdownAmount(
    string Key,
    long Clicks,
    long Installs,
    string? Currency,
    decimal? Value,
    long AmountCount);
