namespace Kyberware.Domain.Analytics;

/// <summary>One value of the dimension with its numbers.</summary>
/// <param name="Key">The value of the dimension. The clicks whose value is not known have the key
/// <c>unknown</c>.</param>
/// <param name="Clicks">The clicks of the group.</param>
/// <param name="Installs">The installations that are attributed to these clicks.</param>
public sealed record BreakdownRow(string Key, long Clicks, long Installs)
{
    /// <summary>
    /// The conversion values of the group, one amount for each currency. A conversion counts when its installation is
    /// attributed to a click of the group, and when it is not older than this click. Empty without such a conversion.
    /// A group has at most 200 amounts, and a report has at most 100,000. The currencies of ISO 4217 come first, and then
    /// the largest amounts.
    /// </summary>
    public required IReadOnlyList<CurrencyAmount> Values { get; init; }

    /// <summary><c>true</c> when <c>values</c> does not have all amounts of the group. Absent when it has all of them.</summary>
    public bool? ValuesTruncated { get; init; }

    /// <summary>Makes the rows of the report from a query that repeats a key for each of its amounts.</summary>
    /// <param name="amounts">The rows of the query, in the order of the report. The rows of one key follow each other. A key
    /// without an amount has one row without a value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One row for each key.</returns>
    /// <remarks>It reads at most <see cref="AnalyticsLimits.MaxBreakdownAmounts"/> rows, whatever the query gives.</remarks>
    public static async Task<IReadOnlyList<BreakdownRow>> ReadAsync(
        IAsyncEnumerable<BreakdownAmount> amounts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(amounts);

        List<BreakdownRow> report = [];
        List<CurrencyAmount> values = [];
        BreakdownAmount? current = null;
        int read = 0;

        await foreach (BreakdownAmount amount in amounts.WithCancellation(cancellationToken))
        {
            if (current is { } open && !string.Equals(open.Key, amount.Key, StringComparison.Ordinal))
            {
                report.Add(Close(open, values));
                values.Clear();
                current = null;
            }

            current ??= amount;

            if (amount.Value is { } value)
            {
                values.Add(new CurrencyAmount { Currency = amount.Currency, Value = value });
            }

            if (++read == AnalyticsLimits.MaxBreakdownAmounts)
            {
                break;
            }
        }

        if (current is { } last)
        {
            report.Add(Close(last, values));
        }

        return report;
    }

    private static BreakdownRow Close(BreakdownAmount key, List<CurrencyAmount> values) =>
        new(key.Key, key.Clicks, key.Installs)
        {
            Values = CurrencyAmount.Sum(values),
            ValuesTruncated = values.Count < key.AmountCount ? true : null,
        };
}
