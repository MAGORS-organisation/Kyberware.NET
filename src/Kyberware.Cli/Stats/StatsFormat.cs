using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// How the statistics show numbers that <see cref="DisplayFormat"/> does not cover: share cells with a bar,
/// conversion values, confidences and differences of rates, all in the invariant culture.
/// </summary>
internal static class StatsFormat
{
    /// <summary>The cells of a full bar.</summary>
    public const int BarWidth = 20;

    /// <summary>The width a percentage is padded to in a share cell: <c>100.0%</c>.</summary>
    private const int PercentWidth = 6;

    /// <summary>The width a percentage is padded to before the base of a rate: <c>14.2%</c>.</summary>
    private const int RateWidth = 5;

    /// <summary>
    /// A share cell: a bar of <see cref="BarWidth"/> cells padded to its full width, a space, then the
    /// percentage padded on the left to six characters, for example <c>████████████████████  34.0%</c>.
    /// </summary>
    /// <param name="barShare">The length of the bar, from 0 to 1: relative to the largest row.</param>
    /// <param name="share">The share shown as a percentage: relative to the total.</param>
    /// <param name="glyphs">The characters of the bar (<see cref="CliContext.Charts"/>).</param>
    /// <returns>The cell.</returns>
    public static string ShareCell(decimal barShare, decimal share, ChartGlyphs glyphs) =>
        UnicodeChart.Bar(barShare, BarWidth, glyphs).PadRight(BarWidth) + " " + DisplayFormat.Percent(share).PadLeft(PercentWidth);

    /// <summary>
    /// A rate cell of the funnel: a bar of <see cref="BarWidth"/> cells padded to its full width and, when there is
    /// a rate, two spaces and the rate, for example <c>██▊                   14.2% of clicks</c>.
    /// </summary>
    /// <param name="barShare">The length of the bar, from 0 to 1.</param>
    /// <param name="rate">The fraction shown, or <see langword="null"/> for the bar alone.</param>
    /// <param name="basis">What the rate is a share of, for example <c>of clicks</c>.</param>
    /// <param name="glyphs">The characters of the bar (<see cref="CliContext.Charts"/>).</param>
    /// <returns>The cell; trailing spaces are left to the table to drop.</returns>
    public static string RateCell(decimal barShare, decimal? rate, string basis, ChartGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(basis);

        string bar = UnicodeChart.Bar(barShare, BarWidth, glyphs).PadRight(BarWidth);
        return rate is decimal fraction ? bar + "  " + DisplayFormat.Percent(fraction).PadLeft(RateWidth) + " " + basis : bar;
    }

    /// <summary>
    /// The conversion values of a row, each with two decimals, a comma between the thousands and its currency; an amount
    /// without a currency is the number alone.
    /// </summary>
    /// <param name="amounts">The amounts, in the order of the server.</param>
    /// <returns>For example <c>1,204.50 EUR, 3.00</c>, or <see langword="null"/> without an amount.</returns>
    public static string? Values(IReadOnlyList<CurrencyAmount> amounts)
    {
        ArgumentNullException.ThrowIfNull(amounts);

        return amounts.Count == 0
            ? null
            : string.Join(", ", amounts.Select(amount =>
                amount.Value.ToString("N2", CultureInfo.InvariantCulture)
                    + (amount.Currency is null ? string.Empty : " " + TerminalText.Reveal(amount.Currency))));
    }

    /// <summary>A confidence with two decimals.</summary>
    /// <param name="value">The confidence, from 0 to 1.</param>
    /// <returns>For example <c>0.71</c>.</returns>
    public static string Confidence(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The difference of two rates in percentage points, with one decimal.</summary>
    /// <param name="difference">The difference of the two fractions; its sign is left out.</param>
    /// <returns>For example <c>0.2 points</c> for 0.0024.</returns>
    public static string Points(decimal difference)
    {
        decimal points = decimal.Round(Math.Abs(difference) * 100m, 1, MidpointRounding.AwayFromZero);
        return points.ToString("0.0", CultureInfo.InvariantCulture) + " points";
    }

    /// <summary>A share of a total with four decimals, rounded half away from zero, as the documents carry it.</summary>
    /// <param name="part">The part.</param>
    /// <param name="total">The total.</param>
    /// <returns>The fraction, for example <c>0.3400</c>; 0 when the total is 0.</returns>
    public static decimal Share(long part, long total)
    {
        if (total == 0)
        {
            return 0.0000m;
        }

        // Adding 0.0000 keeps four decimals also for a whole share, so every document writes the same scale.
        return decimal.Round((decimal)part / total, 4, MidpointRounding.AwayFromZero) + 0.0000m;
    }

    /// <summary>An instant for CSV: <see cref="DisplayFormat.Iso"/> of the instant in UTC.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>For example <c>2026-11-05T17:42:13.0000000+00:00</c>.</returns>
    public static string Instant(DateTimeOffset instant) => DisplayFormat.Iso(instant.ToUniversalTime());

    /// <summary>A number for CSV: invariant, a decimal with the server's scale, no separators.</summary>
    /// <param name="value">The number.</param>
    /// <returns>For example <c>52431</c>.</returns>
    public static string Raw(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A decimal for CSV: invariant, with its scale, no separators.</summary>
    /// <param name="value">The number.</param>
    /// <returns>For example <c>0.0155</c> or <c>1204.5000</c>.</returns>
    public static string Raw(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The length of a bar: a value relative to the largest value.</summary>
    /// <param name="value">The value.</param>
    /// <param name="largest">The largest value; 0 gives no bar.</param>
    /// <returns>The fraction, from 0 to 1.</returns>
    public static decimal Relative(long value, long largest) => largest <= 0 ? 0m : (decimal)value / largest;
}
