using Kyberware.Cli.Analytics;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsScopeTests
{
    private static readonly DateTimeOffset Now = StatsFixtures.Now;

    private static readonly Guid TemplateId = Guid.Parse("0193a7c2-0000-7000-8000-00000000c001");

    [Fact]
    public void Whole_utc_days_name_the_first_and_the_last_day()
    {
        Assert.Equal("2026-09-01 to 2026-09-30 UTC", StatsScope.Period(new TimeWindow(Utc(2026, 9, 1), Utc(2026, 10, 1)), true, StatsFixtures.Bratislava));
        Assert.Equal("2026-09-01 UTC", StatsScope.Period(new TimeWindow(Utc(2026, 9, 1), Utc(2026, 9, 2)), true, StatsFixtures.Bratislava));
    }

    [Fact]
    public void Whole_utc_days_with_a_recent_end_name_the_end_in_local_time()
    {
        Assert.Equal(
            "2026-09-07 00:00 UTC to 2026-12-05 18:42",
            StatsScope.Period(new TimeWindow(Utc(2026, 9, 7), Now), true, StatsFixtures.Bratislava));
    }

    [Fact]
    public void An_exact_period_between_local_midnights_names_its_local_days()
    {
        TimeZoneInfo zone = StatsFixtures.Bratislava;
        DateTimeOffset november = new(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1));

        Assert.Equal("2026-11-01 to 2026-11-30", StatsScope.Period(new TimeWindow(november, november.AddDays(30)), false, zone));
        Assert.Equal("2026-11-01", StatsScope.Period(new TimeWindow(november, november.AddDays(1)), false, zone));
    }

    [Fact]
    public void Any_other_exact_period_names_both_local_times()
    {
        Assert.Equal(
            "2026-11-05 18:42 to 2026-12-05 18:42",
            StatsScope.Period(new TimeWindow(Now - TimeSpan.FromDays(30), Now), false, StatsFixtures.Bratislava));
        Assert.Equal(
            "2026-11-05 17:42 to 2026-12-05 17:42",
            StatsScope.Period(new TimeWindow(Now - TimeSpan.FromDays(30), Now), false, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_filter_text_says_how_far_each_filter_reaches()
    {
        AnalyticsFilter filter = new("7319422148110589953", TemplateId, "SK", "ios", true, "go.example.com/autumn", "Autumn");
        StatsPlan exact = StatsPlan.Exact(new TimeWindow(Now - TimeSpan.FromDays(7), Now));

        Assert.Equal(
            "link go.example.com/autumn · template Autumn · country SK (clicks only) · platform ios (not conversions) · bots included",
            StatsScope.FilterText(filter, FilterReach.Totals, exact));
        Assert.Equal(
            "link go.example.com/autumn · template Autumn · country SK · platform ios · bots included",
            StatsScope.FilterText(filter, FilterReach.Clicks, exact));
        Assert.Equal(
            "link go.example.com/autumn · template Autumn · platform ios",
            StatsScope.FilterText(filter, FilterReach.Installs, exact));
    }

    [Fact]
    public void Without_labels_the_filter_text_names_the_ids()
    {
        AnalyticsFilter filter = new("7319422148110589953", TemplateId, null, null, false);
        StatsPlan exact = StatsPlan.Exact(new TimeWindow(Now - TimeSpan.FromDays(7), Now));

        Assert.Equal(
            "link 7319422148110589953 · template 0193a7c2-0000-7000-8000-00000000c001 · bots excluded",
            StatsScope.FilterText(filter, FilterReach.Clicks, exact));
        Assert.Equal("bots excluded", StatsScope.FilterText(AnalyticsFilter.None, FilterReach.Totals, exact));
        Assert.Equal(string.Empty, StatsScope.FilterText(AnalyticsFilter.None, FilterReach.Installs, exact));
    }

    [Fact]
    public void The_platform_note_of_the_totals_follows_the_plan()
    {
        AnalyticsFilter ios = new(null, null, null, "ios", false);
        StatsPlan exact = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(7), Now), Now, StatsFixtures.Bratislava);
        StatsPlan twoParts = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(90), Now), Now, StatsFixtures.Bratislava);
        StatsPlan onePart = StatsPlan.For(new TimeWindow(Utc(2026, 9, 1), Utc(2026, 10, 1)), Now, TimeZoneInfo.Utc);

        Assert.Equal("platform ios (not conversions) · bots excluded", StatsScope.FilterText(ios, FilterReach.Totals, exact));
        Assert.Equal(
            "platform ios (conversions: only before 2026-12-05 UTC) · bots excluded",
            StatsScope.FilterText(ios, FilterReach.Totals, twoParts));
        Assert.Equal("platform ios (conversions: by install) · bots excluded", StatsScope.FilterText(ios, FilterReach.Totals, onePart));
        Assert.Null(StatsScope.PlatformNote(exact, ios));
        Assert.Equal("(conversions: by install)", StatsScope.PlatformNote(onePart, ios));
    }

    [Fact]
    public void With_a_country_the_totals_are_never_counted_from_daily_totals_so_conversions_are_not_filtered()
    {
        AnalyticsFilter filter = new(null, null, "SK", "ios", false);
        StatsPlan twoParts = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(90), Now), Now, StatsFixtures.Bratislava);

        Assert.Null(StatsScope.PlatformNote(twoParts, filter));
        Assert.Equal(
            "country SK (clicks only) · platform ios (not conversions) · bots excluded",
            StatsScope.FilterText(filter, FilterReach.Totals, twoParts));
        Assert.Equal("country SK · platform ios · bots excluded", StatsScope.FilterText(filter, FilterReach.Clicks, twoParts));
    }

    [Fact]
    public void The_section_heading_joins_the_prefix_the_period_and_the_filters()
    {
        StatsPlan plan = StatsPlan.For(new TimeWindow(Now - TimeSpan.FromDays(30), Now), Now, StatsFixtures.Bratislava);
        AnalyticsFilter filter = new(null, null, "SK", null, false);

        Assert.Equal(
            "By country · 2026-11-05 18:42 to 2026-12-05 18:42 · country SK · bots excluded",
            StatsScope.Heading("By country", plan, filter, FilterReach.Clicks, StatsFixtures.Bratislava));
        Assert.Equal(StatsFixtures.DefaultHeading, StatsScope.Heading(null, plan, AnalyticsFilter.None, FilterReach.Totals, StatsFixtures.Bratislava));
        Assert.Equal(
            "Attribution quality · 2026-11-05 18:42 to 2026-12-05 18:42",
            StatsScope.Heading("Attribution quality", plan, AnalyticsFilter.None, FilterReach.Installs, StatsFixtures.Bratislava));
    }

    [Fact]
    public void A_label_with_a_hidden_character_shows_it_as_a_replacement()
    {
        AnalyticsFilter filter = new("1", null, null, null, false, "go.example.com/\u202Eevil");
        StatsPlan exact = StatsPlan.Exact(new TimeWindow(Now - TimeSpan.FromDays(7), Now));

        Assert.Equal("link go.example.com/\uFFFDevil · bots excluded", StatsScope.FilterText(filter, FilterReach.Clicks, exact));
    }

    [Fact]
    public void The_heading_line_names_the_server_and_the_workspace()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        StatsScope.WriteHeading(capture.Writer, new Uri("https://kyberware.example.com"), Workspace("default"));

        Assert.Equal(["Kyberware CLI " + CliApplication.ProductVersion + "  · kyberware.example.com · workspace default"], capture.StdoutLines);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void A_workspace_the_key_may_not_read_is_not_visible()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        StatsScope.WriteHeading(capture.Writer, new Uri("https://kyberware.example.com"), null);

        Assert.Equal(
            ["Kyberware CLI " + CliApplication.ProductVersion + "  · kyberware.example.com · workspace not visible to this key"],
            capture.StdoutLines);
    }

    [Fact]
    public void A_workspace_name_with_a_hidden_character_shows_it_as_a_replacement()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        StatsScope.WriteHeading(capture.Writer, new Uri("https://kyberware.example.com"), Workspace("Acme\u202Ecorp"));

        Assert.EndsWith("· workspace Acme\uFFFDcorp", Assert.Single(capture.StdoutLines), StringComparison.Ordinal);
    }

    [Fact]
    public void The_machine_formats_get_no_heading_line()
    {
        using OutputCapture capture = new(OutputFormat.Json);

        StatsScope.WriteHeading(capture.Writer, new Uri("https://kyberware.example.com"), Workspace("default"));

        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    private static TenantResponse Workspace(string name) =>
        new()
        {
            Id = Guid.Parse("0193a7c2-5b1e-7c3d-9f00-1234567890ab"),
            Slug = "default",
            Name = name,
            Status = "active",
            ConsentMode = "aggregate_only",
            CreatedAt = Utc(2026, 11, 30),
        };

    private static DateTimeOffset Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);
}
