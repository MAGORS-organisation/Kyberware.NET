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
    public void Group_MakesOneRowOfEachKey_InTheOrderOfTheQuery()
    {
        IReadOnlyList<BreakdownRow> rows = BreakdownRow.Group(
        [
            ("SK", 20, 3, "USD", 5m),
            ("SK", 20, 3, null, 3m),
            ("SK", 20, 3, "EUR", 120.5m),
            ("DE", 20, 1, null, null),
            ("sk", 1, 0, "EUR", 1m),
        ]);

        Assert.Equal(
            ["SK 20 3 [EUR=120.5;USD=5;unknown=3]", "DE 20 1 []", "sk 1 0 [EUR=1]"],
            rows.Select(row => $"{row.Key} {row.Clicks} {row.Installs} [{CurrencyAmount.ToText(row.Values)}]"));
    }

    [Fact]
    public void Group_KeepsAnAmountOfZero_BecauseItIsAConversionWithAValue()
    {
        BreakdownRow row = Assert.Single(BreakdownRow.Group([("SK", 1, 1, "EUR", 0.0000m)]));

        Assert.Equal(0m, Assert.Single(row.Values).Value);
    }

    [Fact]
    public void Group_WithoutARow_HasNoRow() => Assert.Empty(BreakdownRow.Group([]));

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
                new BreakdownRow("DE", 1, 1) { Values = [] },
            ],
        };

        Assert.Equal(
            """
            {"dimension":"country","rows":[{"key":"SK","clicks":2,"installs":2,"values":[{"currency":"EUR","value":120.5000},{"value":3.0000}]},{"key":"DE","clicks":1,"installs":1,"values":[]}]}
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

    private static CurrencyAmount Amount(string? currency, decimal value) => new() { Currency = currency, Value = value };
}
