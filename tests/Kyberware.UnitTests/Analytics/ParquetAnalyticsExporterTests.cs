using System.Globalization;

using Kyberware.Analytics.Postgres;
using Kyberware.Domain.Analytics;

using Parquet.Schema;
using Parquet.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>The Parquet file of a breakdown, read back as another program reads it.</summary>
public sealed class ParquetAnalyticsExporterTests
{
    [Fact]
    public async Task WriteBreakdownAsync_WritesTheAmountsOfARow_AsAList()
    {
        using var output = new MemoryStream();

        await new ParquetAnalyticsExporter().WriteBreakdownAsync(
            output,
            "country",
            [
                new BreakdownRow("SK", Clicks: 12, Installs: 3)
                {
                    Values =
                    [
                        new CurrencyAmount { Currency = "EUR", Value = 120.5000m },
                        new CurrencyAmount { Currency = "USD", Value = -5.0000m },
                        new CurrencyAmount { Value = 99_999_999_999_999.9999m },
                    ],
                },
                new BreakdownRow("DE", Clicks: 7, Installs: 1) { Values = [] },
                new BreakdownRow("unknown", Clicks: 1, Installs: 1) { Values = [new CurrencyAmount { Currency = "CZK", Value = 0m }] },
            ],
            TestContext.Current.CancellationToken);

        output.Position = 0;
        DeserializationResult<Dictionary<string, object>> file =
            await ParquetSerializer.DeserializeUntypedAsync(output, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["dimension", "key", "clicks", "installs", "values"], file.Schema.Fields.Select(field => field.Name));
        Assert.IsType<ListField>(file.Schema.Fields[^1]);
        Assert.Equal(
            [
                "country SK 12 3 [EUR 120.5, USD -5, null 99999999999999.9999]",
                "country DE 7 1 []",
                "country unknown 1 1 [CZK 0]",
            ],
            file.Data.Select(Describe));
    }

    private static string Describe(Dictionary<string, object> row)
    {
        // The reader leaves a null out.
        IEnumerable<string> amounts = ((IEnumerable<object>)row["values"])
            .Cast<Dictionary<string, object>>()
            .Select(amount => string.Create(
                CultureInfo.InvariantCulture,
                $"{amount.GetValueOrDefault("currency", "null")} {(decimal)amount["value"]:0.####}"));

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{row["dimension"]} {row["key"]} {row["clicks"]} {row["installs"]} [{string.Join(", ", amounts)}]");
    }
}
