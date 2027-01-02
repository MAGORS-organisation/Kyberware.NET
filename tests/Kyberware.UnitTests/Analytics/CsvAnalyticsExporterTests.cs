using System.Text;

using Kyberware.Analytics.Postgres;
using Kyberware.Domain.Analytics;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>
/// Regression tests for CSV export formula neutralization.
/// </summary>
public sealed class CsvAnalyticsExporterTests
{
    [Theory]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    [InlineData("+SUM(A1:A2)", "'+SUM(A1:A2)")]
    [InlineData("-1+2", "'-1+2")]
    [InlineData("@HYPERLINK(\"https://evil.example\")", "'@HYPERLINK(\"\"https://evil.example\"\")")]
    [InlineData("\t=cmd", "'\t=cmd")]
    [InlineData("=already\"quoted", "'=already\"\"quoted")]
    public async Task WriteBreakdownAsync_PrefixesFormulaTriggerCharacters(string key, string expectedCellContent)
    {
        var exporter = new CsvAnalyticsExporter();
        using var output = new MemoryStream();

        await exporter.WriteBreakdownAsync(
            output,
            "utm_source",
            [new BreakdownRow(key, Clicks: 5, Installs: 1) { Values = [] }],
            TestContext.Current.CancellationToken);

        string csv = Encoding.UTF8.GetString(output.ToArray());
        string[] lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Contains(expectedCellContent, lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteBreakdownAsync_LeavesOrdinaryValuesUnprefixed()
    {
        var exporter = new CsvAnalyticsExporter();
        using var output = new MemoryStream();

        await exporter.WriteBreakdownAsync(
            output,
            "country",
            [new BreakdownRow("SK", Clicks: 12, Installs: 3) { Values = [new CurrencyAmount { Currency = "EUR", Value = 42.5m }] }],
            TestContext.Current.CancellationToken);

        string csv = Encoding.UTF8.GetString(output.ToArray());
        string[] lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("country,SK,12,3,EUR=42.5,", lines[1]);
    }

    [Fact]
    public async Task WriteBreakdownAsync_WritesTheAmountsOfARow_AsOneCell()
    {
        var exporter = new CsvAnalyticsExporter();
        using var output = new MemoryStream();

        await exporter.WriteBreakdownAsync(
            output,
            "country",
            [
                new BreakdownRow("SK", Clicks: 12, Installs: 3)
                {
                    Values =
                    [
                        new CurrencyAmount { Currency = "EUR", Value = 120.5000m },
                        new CurrencyAmount { Currency = "USD", Value = -5.0000m },
                        new CurrencyAmount { Value = 3.0000m },
                    ],
                },
                new BreakdownRow("DE", Clicks: 7, Installs: 1) { Values = [], ValuesTruncated = true },
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "dimension,key,clicks,installs,values,values_truncated\r\ncountry,SK,12,3,EUR=120.5000;USD=-5.0000;unknown=3.0000,\r\ncountry,DE,7,1,,true\r\n",
            Encoding.UTF8.GetString(output.ToArray()));
    }
}
