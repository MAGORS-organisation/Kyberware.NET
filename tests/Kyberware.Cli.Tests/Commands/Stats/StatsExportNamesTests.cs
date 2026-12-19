using Kyberware.Cli.Analytics;
using Kyberware.Cli.Commands.Stats;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsExportNamesTests
{
    private static readonly DateTimeOffset Now = StatsFixtures.Now;

    [Theory]
    [InlineData(null, false, "timeseries")]
    [InlineData(null, true, "breakdown")]
    [InlineData(" TimeSeries ", false, "timeseries")]
    [InlineData("BREAKDOWN", true, "breakdown")]
    [InlineData("quality", false, "attribution_quality")]
    [InlineData("Attribution-Quality", false, "attribution_quality")]
    [InlineData("attribution_quality", false, "attribution_quality")]
    public void The_report_is_read_or_inferred_from_the_dimension(string? text, bool dimensionGiven, string expected) =>
        Assert.Equal(expected, StatsExportNames.ParseReport(text, dimensionGiven));

    [Fact]
    public void An_unknown_report_is_refused_without_repeating_a_key()
    {
        CliException error = Assert.Throws<CliException>(() => StatsExportNames.ParseReport(CliHarness.ApiKey, false));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.EndsWith("\" is not a report. Use timeseries, breakdown or quality.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, "csv")]
    [InlineData(null, "-", "csv")]
    [InlineData(null, "report.parquet", "parquet")]
    [InlineData(null, "REPORT.CSV", "csv")]
    [InlineData(null, "report.txt", "csv")]
    [InlineData(" Parquet ", null, "parquet")]
    [InlineData("parquet", "report.bin", "parquet")]
    [InlineData("csv", "report.csv", "csv")]
    [InlineData("parquet", "-", "parquet")]
    public void The_format_comes_from_the_option_else_from_the_file_name_else_csv(string? format, string? file, string expected) =>
        Assert.Equal(expected, StatsExportNames.ResolveFormat(format, file));

    [Theory]
    [InlineData("xlsx", null, "--format must be csv or parquet.")]
    [InlineData("csv", "report.parquet", "The file name ends in .parquet, but --format is csv.")]
    [InlineData("parquet", "out/report.csv", "The file name ends in .csv, but --format is parquet.")]
    public void A_format_that_is_unknown_or_contradicts_the_file_name_is_refused(string format, string? file, string message)
    {
        CliException error = Assert.Throws<CliException>(() => StatsExportNames.ResolveFormat(format, file));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void The_default_name_of_an_exact_period_uses_its_local_days()
    {
        StatsPlan plan = StatsPlan.ForExport(new TimeWindow(Now - TimeSpan.FromDays(30), Now), Now, StatsFixtures.Bratislava);

        Assert.Equal(
            "kyberware-timeseries-day-20261105-20261205.csv",
            StatsExportNames.Default(StatsExportNames.TimeSeries, StatsGrain.Day, null, plan, StatsFixtures.Bratislava, StatsExportNames.Csv));
        Assert.Equal(
            "kyberware-attribution-quality-20261105-20261205.parquet",
            StatsExportNames.Default(StatsExportNames.Quality, null, null, plan, StatsFixtures.Bratislava, StatsExportNames.Parquet));
    }

    [Fact]
    public void The_local_days_follow_the_zone()
    {
        StatsPlan plan = StatsPlan.Exact(new TimeWindow(Now - TimeSpan.FromDays(30), Now));

        Assert.Equal(
            "kyberware-timeseries-hour-20261106-20261206.csv",
            StatsExportNames.Default(StatsExportNames.TimeSeries, StatsGrain.Hour, null, plan, StatsFixtures.Auckland, StatsExportNames.Csv));
        Assert.Equal(
            "kyberware-timeseries-hour-20261105-20261205.csv",
            StatsExportNames.Default(StatsExportNames.TimeSeries, StatsGrain.Hour, null, plan, StatsFixtures.Honolulu, StatsExportNames.Csv));
    }

    [Fact]
    public void The_default_name_of_a_period_in_whole_utc_days_uses_its_utc_days_and_the_last_day_included()
    {
        TimeWindow september = TimeWindow.Parse("2026-09-01", "2026-09-30", null, Now, StatsFixtures.Auckland);
        StatsPlan plan = StatsPlan.ForExport(september, Now, StatsFixtures.Auckland);

        Assert.Equal(
            "kyberware-breakdown-country-20260901-20260930.csv",
            StatsExportNames.Default(StatsExportNames.Breakdown, null, StatsDimension.Parse("country"), plan, StatsFixtures.Auckland, StatsExportNames.Csv));
        Assert.Equal(
            "kyberware-breakdown-ab-variant-20260901-20260930.parquet",
            StatsExportNames.Default(StatsExportNames.Breakdown, null, StatsDimension.AbVariant, plan, StatsFixtures.Auckland, StatsExportNames.Parquet));
    }

    [Fact]
    public void The_default_name_of_an_export_that_ends_early_names_its_last_whole_day()
    {
        StatsPlan plan = StatsPlan.ForExport(new TimeWindow(Now - TimeSpan.FromDays(90), Now), Now, StatsFixtures.Bratislava);

        Assert.Equal(
            "kyberware-timeseries-week-20260907-20261204.csv",
            StatsExportNames.Default(StatsExportNames.TimeSeries, StatsGrain.Week, null, plan, StatsFixtures.Bratislava, StatsExportNames.Csv));
    }
}
