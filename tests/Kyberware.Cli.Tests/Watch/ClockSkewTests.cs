using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class ClockSkewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_difference_is_the_server_clock_minus_the_local_one()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), ClockSkew.Measure(Now + TimeSpan.FromMinutes(5), Now));
        Assert.Equal(TimeSpan.FromSeconds(-30), ClockSkew.Measure(Now - TimeSpan.FromSeconds(30), Now));
    }

    [Fact]
    public void Without_a_date_nothing_is_measured()
    {
        Assert.Null(ClockSkew.Measure(null, Now));
    }

    [Theory]
    [InlineData(60, 2)]
    [InlineData(30, 2)]
    [InlineData(600, 20)]
    [InlineData(900, 30)]
    [InlineData(86_400, 2_880)]
    public void The_tolerance_is_2_seconds_or_a_thirtieth_of_the_window(int windowSeconds, int toleranceSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(toleranceSeconds), ClockSkew.Tolerance(TimeSpan.FromSeconds(windowSeconds)));
    }

    [Theory]
    [InlineData(0, 3, true)]
    [InlineData(0, -3, true)]
    [InlineData(0, 2, false)]
    [InlineData(0, -2, false)]
    [InlineData(300, 301, false)]
    [InlineData(300, 0, true)]
    [InlineData(-300, -297, true)]
    public void A_calibration_is_needed_beyond_the_tolerance_either_way(int usedSeconds, int measuredSeconds, bool needed)
    {
        Assert.Equal(
            needed,
            ClockSkew.NeedsCalibration(TimeSpan.FromSeconds(usedSeconds), TimeSpan.FromSeconds(measuredSeconds), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void Without_a_measurement_no_calibration_is_needed()
    {
        Assert.False(ClockSkew.NeedsCalibration(TimeSpan.Zero, null, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void A_longer_window_tolerates_a_larger_difference()
    {
        Assert.False(ClockSkew.NeedsCalibration(TimeSpan.Zero, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(15)));
        Assert.True(ClockSkew.NeedsCalibration(TimeSpan.Zero, TimeSpan.FromSeconds(31), TimeSpan.FromMinutes(15)));
    }
}
