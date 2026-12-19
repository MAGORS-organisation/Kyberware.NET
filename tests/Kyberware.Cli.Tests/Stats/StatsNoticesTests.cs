using Kyberware.Cli.Analytics;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsNoticesTests
{
    private static readonly StatsDimension Country = StatsDimension.Parse("country");

    [Fact]
    public void The_top_rows_notice_names_what_is_shown_and_how_to_see_more()
    {
        Assert.Equal(
            "Showing the top 10 of 37 countries. Add a larger --limit, at most 5000, to see more.",
            StatsNotices.Top(Country, 10, 37));
        Assert.Equal(
            "Showing the top country of 37 countries. Add a larger --limit, at most 5000, to see more.",
            StatsNotices.Top(Country, 1, 37));
        Assert.Equal(
            "Showing the top 5,000 of 6,000 countries, the most this command shows.",
            StatsNotices.Top(Country, 5000, 6000));
    }

    [Fact]
    public void The_footer_counts_the_values_in_the_singular_or_the_plural()
    {
        Assert.Equal("3 links · for scripts: --json", StatsNotices.Footer(StatsDimension.Link, 3));
        Assert.Equal("1 channel · for scripts: --json", StatsNotices.Footer(StatsDimension.Channel, 1));
        Assert.Equal("1,204 OS families · for scripts: --json", StatsNotices.Footer(StatsDimension.Parse("os-family"), 1204));
        Assert.Equal("for scripts: --json", StatsNotices.ScriptsFooter);
    }

    [Fact]
    public void The_notices_about_cut_rows_and_single_clicks_name_the_dimension()
    {
        Assert.Equal(
            "There may be more channels than the 5,000 the server returned; shares and totals cover those only.",
            StatsNotices.MoreValues("channels", 5000));
        Assert.Equal(
            "Clicks older than 30 days may be missing: the server ranks by region only from single clicks, which Kyberware keeps for 30 days by default.",
            StatsNotices.RawDimension(StatsDimension.Parse("region")));
        Assert.Equal(
            "Clicks older than 30 days may be missing: the server ranks by A/B variant only from single clicks, which Kyberware keeps for 30 days by default.",
            StatsNotices.RawDimension(StatsDimension.AbVariant));
    }

    [Theory]
    [InlineData("SK", null, "--country")]
    [InlineData(null, "ios", "--platform")]
    [InlineData("SK", "android", "--country and --platform")]
    [InlineData("SK", "unknown", "--country")]
    public void A_filter_that_matched_no_click_points_at_the_consent_mode(string? country, string? platform, string option)
    {
        AnalyticsFilter filter = new(null, null, country, platform, false);

        Assert.Equal(
            "No clicks matched " + option
                + ": clicks recorded in consent mode off carry no country or platform. `kyberware workspace show` shows the consent mode.",
            StatsNotices.ConsentFilter(filter, 0));
    }

    [Fact]
    public void The_consent_note_needs_a_filter_and_no_click()
    {
        Assert.Null(StatsNotices.ConsentFilter(new AnalyticsFilter(null, null, "SK", null, false), 1));
        Assert.Null(StatsNotices.ConsentFilter(new AnalyticsFilter(null, null, null, "unknown", false), 0));
        Assert.Null(StatsNotices.ConsentFilter(AnalyticsFilter.None, 0));
    }

    [Fact]
    public void An_export_that_ends_early_says_where_and_how_to_get_the_rest()
    {
        Assert.Equal(
            "The report ends at 2026-12-05 01:00 (midnight UTC): a period that starts more than 30 days ago is exported in whole UTC days "
                + "up to the start of today. Export the rest separately with --from 2026-12-05T00:00Z and the same options.",
            StatsNotices.EndsEarly(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), StatsFixtures.Bratislava));
    }

    [Fact]
    public void The_summary_sentences_carry_their_numbers_and_pointers()
    {
        Assert.Equal(
            "Of 6,523 installs, 78.0% were matched with certainty, 14.0% estimated and 8.0% not matched. Details: `kyberware stats quality`.",
            StatsNotices.QualityLine(6523, 5088, 913, 522, string.Empty));
        Assert.Equal(
            "All channels: `kyberware stats breakdown channel` with the same options.",
            StatsNotices.AllChannels(" with the same options"));
        Assert.Equal("other (3 channels)", StatsNotices.OtherChannels(3));
        Assert.Equal("Change compares with 2026-10-06 to 2026-11-04 UTC.", StatsNotices.ComparesWith("2026-10-06 to 2026-11-04 UTC"));
        Assert.Equal("Estimated matches have a mean confidence of 0.71.", StatsNotices.EstimatedConfidence(0.71m));
    }

    [Fact]
    public void Commands_in_the_notices_are_in_backticks_and_options_are_plain()
    {
        Assert.Contains("`kyberware workspace show`", StatsNotices.ConsentDimension, StringComparison.Ordinal);
        Assert.Contains(" --last 90d.", StatsNotices.NothingCounted, StringComparison.Ordinal);
        Assert.DoesNotContain("`", StatsNotices.UtcDays, StringComparison.Ordinal);
        Assert.Equal(
            "Every click counted as unknown: the clicks did not carry this value (for example no referrer, or an address the server cannot place), or they were recorded in consent mode off, which keeps no country, region, platform, device, language or referrer. `kyberware workspace show` shows the consent mode.",
            StatsNotices.ConsentDimension);
    }
}
