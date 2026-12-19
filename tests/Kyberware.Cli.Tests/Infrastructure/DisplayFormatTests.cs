using System.Globalization;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class DisplayFormatTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(7, "7")]
    [InlineData(999, "999")]
    [InlineData(1204, "1,204")]
    [InlineData(1234567, "1,234,567")]
    [InlineData(-1204, "-1,204")]
    public void Counts_have_a_comma_between_the_thousands(long value, string expected) =>
        Assert.Equal(expected, DisplayFormat.Count(value));

    [Theory]
    [InlineData("0.124", "12.4%")]
    [InlineData("1", "100.0%")]
    [InlineData("0", "0.0%")]
    [InlineData("0.5", "50.0%")]
    [InlineData("0.00049", "0.0%")]
    [InlineData("0.00051", "0.1%")]
    [InlineData("0.12345", "12.3%")]
    [InlineData("0.12350", "12.4%")]
    [InlineData("0.0004", "0.0%")]
    [InlineData("-0.0004", "0.0%")]
    [InlineData("-0.25", "-25.0%")]
    [InlineData("1.5", "150.0%")]
    public void Percent_has_one_decimal_rounded_half_away_from_zero_and_no_space(string ratio, string expected) =>
        Assert.Equal(expected, DisplayFormat.Percent(decimal.Parse(ratio, CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(532, "532 bytes")]
    [InlineData(999, "999 bytes")]
    [InlineData(1000, "1.0 kB")]
    [InlineData(1400, "1.4 kB")]
    [InlineData(999_949, "999.9 kB")]
    [InlineData(999_950, "1.0 MB")]
    [InlineData(12_400_000, "12.4 MB")]
    [InlineData(3_100_000_000, "3.1 GB")]
    [InlineData(5_000_000_000_000, "5.0 TB")]
    [InlineData(long.MaxValue, "9.2 EB")]
    public void Sizes_are_in_powers_of_1000_with_one_decimal(long bytes, string expected) =>
        Assert.Equal(expected, DisplayFormat.Bytes(bytes));

    [Fact]
    public void A_negative_size_is_a_programming_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DisplayFormat.Bytes(-1));

    [Fact]
    public void Numbers_ignore_the_current_culture()
    {
        // The tests run with invariant globalization, so a German-like culture is built by hand.
        CultureInfo german = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        german.NumberFormat.NumberDecimalSeparator = ",";
        german.NumberFormat.NumberGroupSeparator = ".";
        german.NumberFormat.PercentDecimalSeparator = ",";
        german.NumberFormat.PercentGroupSeparator = ".";
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = german;

            Assert.Equal("1,204", DisplayFormat.Count(1204));
            Assert.Equal("12.4%", DisplayFormat.Percent(0.124m));
            Assert.Equal("12.4 MB", DisplayFormat.Bytes(12_400_000));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
