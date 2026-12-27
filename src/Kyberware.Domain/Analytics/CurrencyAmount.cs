namespace Kyberware.Domain.Analytics;

/// <summary>The sum of the conversion values in one currency.</summary>
public sealed record CurrencyAmount
{
    /// <summary>What <see cref="ToText"/> writes for values without a currency. A breakdown has the same word for a key that
    /// is not known.</summary>
    private const string UnknownCurrency = "unknown";

    /// <summary>ISO 4217 code of the currency, for example <c>EUR</c>. Absent for the values that an app sent without a
    /// code of three letters.</summary>
    public string? Currency { get; init; }

    /// <summary>The sum. It can be negative, because an app can report a refund as a negative value.</summary>
    public required decimal Value { get; init; }

    /// <summary>Adds the amounts of each currency.</summary>
    /// <param name="amounts">Amounts in any order. A currency can be there more than once.</param>
    /// <returns>One amount for each currency, sorted by its code. The amount without a currency is the last one.</returns>
    public static IReadOnlyList<CurrencyAmount> Sum(IEnumerable<CurrencyAmount> amounts)
    {
        ArgumentNullException.ThrowIfNull(amounts);

        return
        [
            .. amounts.GroupBy(amount => amount.Currency, StringComparer.Ordinal)
                .OrderBy(group => group.Key is null)
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new CurrencyAmount { Currency = group.Key, Value = group.Sum(amount => amount.Value) }),
        ];
    }

    /// <summary>Writes amounts as one text, for a file format that has no lists.</summary>
    /// <param name="amounts">The amounts, in the order of the text.</param>
    /// <returns>For example <c>EUR=120.5000;unknown=3.0000</c>, or an empty text without an amount.</returns>
    public static string ToText(IEnumerable<CurrencyAmount> amounts)
    {
        ArgumentNullException.ThrowIfNull(amounts);

        return string.Join(
            ';',
            amounts.Select(amount => (amount.Currency ?? UnknownCurrency) + "=" + amount.Value.ToString(CultureInfo.InvariantCulture)));
    }
}
