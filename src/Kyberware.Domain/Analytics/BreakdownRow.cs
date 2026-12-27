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
