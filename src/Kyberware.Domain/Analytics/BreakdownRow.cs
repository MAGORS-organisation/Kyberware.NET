namespace Kyberware.Domain.Analytics;

/// <summary>
/// One row of a dimensional breakdown report, for example clicks per country or per
/// campaign. Rows are ordered by <c>clicks</c> descending and truncated to the <c>limit</c>
/// query parameter.
/// </summary>
/// <param name="Key">Value of the grouped dimension. Never <see langword="null"/>: rows whose
/// dimension is unknown are reported under the literal key <c>unknown</c> rather than dropped,
/// so the sum of the rows always matches the totals.</param>
/// <param name="Clicks">Number of clicks in the group.</param>
/// <param name="Installs">Number of installs attributed to the group.</param>
public sealed record BreakdownRow(string Key, long Clicks, long Installs)
{
    /// <summary>
    /// The conversion values of the group, one amount for each currency. A conversion counts when its installation is
    /// attributed to a click of the group, and when it is not older than this click. Empty without such a conversion.
    /// </summary>
    public required IReadOnlyList<CurrencyAmount> Values { get; init; }

    /// <summary>Makes the rows of the report from a query that repeats a key for each of its amounts.</summary>
    /// <param name="rows">The rows of the query, in the order of the report. A key without an amount has one row without a
    /// value.</param>
    /// <returns>One row for each key.</returns>
    public static IReadOnlyList<BreakdownRow> Group(
        IEnumerable<(string Key, long Clicks, long Installs, string? Currency, decimal? Value)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return
        [
            .. rows.GroupBy(row => (row.Key, row.Clicks, row.Installs), row => (row.Currency, row.Value))
                .Select(amounts => new BreakdownRow(amounts.Key.Key, amounts.Key.Clicks, amounts.Key.Installs)
                {
                    Values = CurrencyAmount.Sum(
                        from amount in amounts
                        where amount.Value is not null
                        select new CurrencyAmount { Currency = amount.Currency, Value = amount.Value!.Value }),
                }),
        ];
    }
}
