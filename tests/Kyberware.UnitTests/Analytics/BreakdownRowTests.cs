using System.Text.Json;

using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>How the rows of a breakdown query become rows of the report, with one amount for each currency.</summary>
public sealed class BreakdownRowTests
{
    [Fact]
    public async Task ReadAsync_MakesOneRowOfEachKey_InTheOrderOfTheQuery()
    {
        IReadOnlyList<BreakdownRow> rows = await ReadAsync(
            new("SK", 20, 3, "USD", 5m, 3),
            new("SK", 20, 3, null, 3m, 3),
            new("SK", 20, 3, "EUR", 120.5m, 3),
            new("DE", 20, 1, null, null, 0),
            new("sk", 1, 0, "EUR", 1m, 1));

        Assert.Equal(
            ["SK 20 3 [EUR=120.5;USD=5;unknown=3]", "DE 20 1 []", "sk 1 0 [EUR=1]"],
            rows.Select(row => $"{row.Key} {row.Clicks} {row.Installs} [{CurrencyAmount.ToText(row.Values)}]"));
        Assert.All(rows, row => Assert.Null(row.ValuesTruncated));
    }

    [Fact]
    public async Task ReadAsync_KeepsAnAmountOfZero_BecauseItIsAConversionWithAValue()
    {
        BreakdownRow row = Assert.Single(await ReadAsync(new BreakdownAmount("SK", 1, 1, "EUR", 0.0000m, 1)));

        Assert.Equal(0m, Assert.Single(row.Values).Value);
    }

    [Fact]
    public async Task ReadAsync_WithoutARow_HasNoRow() => Assert.Empty(await ReadAsync());

    [Fact]
    public async Task ReadAsync_MarksOnlyTheKeysWithoutAllAmounts()
    {
        IReadOnlyList<BreakdownRow> rows = await ReadAsync(
            new("SK", 3, 1, "EUR", 1m, 2), new("DE", 2, 1, "EUR", 1m, 1), new("CZ", 1, 0, null, null, 0));

        Assert.Equal([true, null, null], rows.Select(row => row.ValuesTruncated));
    }

    [Fact]
    public async Task ReadAsync_StopsAtTheMostAmountsOfAReport_WhateverTheQueryGives()
    {
        int read = 0;

        BreakdownRow row = Assert.Single(await BreakdownRow.ReadAsync(Endless(), TestContext.Current.CancellationToken));

        Assert.Equal(AnalyticsLimits.MaxBreakdownAmounts, read);
        Assert.Equal(AnalyticsLimits.MaxBreakdownAmounts, row.Values.Single().Value);
        Assert.True(row.ValuesTruncated);

        async IAsyncEnumerable<BreakdownAmount> Endless()
        {
            await Task.CompletedTask;

            while (true)
            {
                read++;
                yield return new BreakdownAmount("SK", 1, 1, "EUR", 1m, long.MaxValue);
            }
        }
    }

    [Fact]
    public void EachRealCurrency_AndEachKey_FitsIntoTheLimits()
    {
        Assert.InRange(CurrencyCodes.Known.Count, 170, AnalyticsLimits.MaxAmountsPerKey);
        Assert.Equal(CurrencyCodes.Known.Order(StringComparer.Ordinal).Distinct(), CurrencyCodes.Known);
        Assert.All(CurrencyCodes.Known, code => Assert.Matches("^[A-Z]{3}$", code));

        // A store reads this number of rows, and each key needs one of them.
        Assert.True(AnalyticsLimits.MaxBreakdownAmounts >= AnalyticsLimits.MaxExportRows);
    }

    [Fact]
    public void Sum_AddsTheAmountsOfOneCurrency_AndPutsTheAmountWithoutACurrencyLast()
    {
        IReadOnlyList<CurrencyAmount> sum = CurrencyAmount.Sum(
        [
            Amount(null, 1.0000m), Amount("USD", 2.5000m), Amount("EUR", 1.2500m), Amount(null, 0.5000m), Amount("EUR", -3.0000m),
        ]);

        Assert.Equal([Amount("EUR", -1.7500m), Amount("USD", 2.5000m), Amount(null, 1.5000m)], sum);
    }

    [Fact]
    public void ToText_WritesEachAmountWithItsCurrency_AndTheScaleOfTheSum()
    {
        Assert.Equal(
            "EUR=120.5000;USD=-5.0000;unknown=3.0000",
            CurrencyAmount.ToText([Amount("EUR", 120.5000m), Amount("USD", -5.0000m), Amount(null, 3.0000m)]));
        Assert.Equal(string.Empty, CurrencyAmount.ToText([]));
    }

    [Fact]
    public void TheAnswer_LeavesTheCurrencyOut_WhenThereIsNone_AndNeverTheList()
    {
        BreakdownResponse report = new()
        {
            Dimension = "country",
            Rows =
            [
                new BreakdownRow("SK", 2, 2) { Values = [Amount("EUR", 120.5000m), Amount(null, 3.0000m)] },
                new BreakdownRow("DE", 1, 1) { Values = [], ValuesTruncated = true },
            ],
        };

        Assert.Equal(
            """
            {"dimension":"country","rows":[{"key":"SK","clicks":2,"installs":2,"values":[{"currency":"EUR","value":120.5000},{"value":3.0000}]},{"key":"DE","clicks":1,"installs":1,"values":[],"values_truncated":true}]}
            """,
            JsonSerializer.Serialize(report, KyberwareJson.Default));
    }

    [Fact]
    public void AnAnswerWithoutTheList_CannotBeRead()
    {
        // A server before 1.0.0-b1 has "value" in its place. A reader must not take this answer for one without conversions.
        const string Old = """{"dimension":"country","rows":[{"key":"SK","clicks":2,"installs":2,"value":125.5}]}""";

        JsonException error = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BreakdownResponse>(Old, KyberwareJson.Default));

        Assert.Contains("values", error.Message, StringComparison.Ordinal);
    }

    private static Task<IReadOnlyList<BreakdownRow>> ReadAsync(params BreakdownAmount[] amounts) =>
        BreakdownRow.ReadAsync(amounts.ToAsyncEnumerable(), TestContext.Current.CancellationToken);

    private static CurrencyAmount Amount(string? currency, decimal value) => new() { Currency = currency, Value = value };
}
