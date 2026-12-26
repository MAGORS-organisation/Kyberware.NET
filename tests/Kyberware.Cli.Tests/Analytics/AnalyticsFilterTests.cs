using Kyberware.Cli.Analytics;

namespace Kyberware.Cli.Tests.Analytics;

public sealed class AnalyticsFilterTests
{
    private const string LinkId = "7319422148110589953";

    private static readonly Guid CampaignId = new("0193a7c2-0000-7000-8000-00000000c001");

    private static readonly TimeWindow Window = new(
        new DateTimeOffset(2026, 11, 5, 18, 42, 13, TimeSpan.FromHours(1)),
        new DateTimeOffset(2026, 12, 5, 18, 42, 13, TimeSpan.FromHours(1)));

    private static readonly AnalyticsFilter Everything = new(
        LinkId,
        CampaignId,
        "SK",
        "ios",
        IncludeBots: true,
        LinkLabel: "go.example.com/autumn",
        TemplateLabel: "Autumn sale");

    [Fact]
    public void The_query_holds_the_period_and_every_filter_in_order_and_never_the_labels()
    {
        Dictionary<string, string?> query = Everything.ToQuery(Window);

        KeyValuePair<string, string?>[] expected =
        [
            new("from", "2026-11-05T17:42:13Z"),
            new("to", "2026-12-05T17:42:13Z"),
            new("link_id", LinkId),
            new("campaign_id", "0193a7c2-0000-7000-8000-00000000c001"),
            new("country", "SK"),
            new("platform", "ios"),
            new("include_bots", "true"),
        ];
        Assert.Equal(expected, query.ToArray());
        Assert.DoesNotContain(query.Values, value => value is "go.example.com/autumn" or "Autumn sale");
    }

    [Fact]
    public void Without_a_window_neither_from_nor_to_is_sent()
    {
        Dictionary<string, string?> query = Everything.ToQuery(null);

        Assert.False(query.ContainsKey("from"));
        Assert.False(query.ContainsKey("to"));
        Assert.Equal(["link_id", "campaign_id", "country", "platform", "include_bots"], query.Keys.ToArray());
    }

    [Fact]
    public void A_report_that_counts_no_clicks_gets_neither_the_country_nor_the_bots()
    {
        Assert.Equal(["from", "to", "link_id", "campaign_id", "platform"], Everything.ToQuery(Window, clicks: false).Keys.ToArray());
    }

    [Fact]
    public void Absent_filters_are_left_out_and_bots_are_sent_only_when_included()
    {
        Assert.Equal(["from", "to"], AnalyticsFilter.None.ToQuery(Window).Keys.ToArray());
        Assert.Empty(AnalyticsFilter.None.ToQuery(null));
        Assert.Equal(
            ["include_bots"],
            new AnalyticsFilter(null, null, null, "bot", IncludeBots: true).ToQuery(null).Keys.Where(key => key != "platform").ToArray());
    }

    [Fact]
    public void The_totals_say_how_far_country_and_platform_reach()
    {
        Assert.Equal(
            "link go.example.com/autumn · template Autumn sale · country SK (clicks only) · platform ios (not conversions) · bots included",
            Everything.Describe(FilterReach.Totals));
    }

    [Fact]
    public void The_totals_take_the_platform_note_of_the_caller()
    {
        Assert.Equal(
            "platform ios (conversions: by install) · bots excluded",
            new AnalyticsFilter(null, null, null, "ios", IncludeBots: false).Describe(FilterReach.Totals, "(conversions: by install)"));
    }

    [Fact]
    public void Numbers_counted_through_their_click_name_every_filter_plainly()
    {
        Assert.Equal(
            "link go.example.com/autumn · template Autumn sale · country SK · platform ios · bots included",
            Everything.Describe(FilterReach.Clicks));
        Assert.Equal(
            "platform ios · bots excluded",
            new AnalyticsFilter(null, null, null, "ios", IncludeBots: false).Describe(FilterReach.Clicks, "(conversions: by install)"));
    }

    [Fact]
    public void Installs_leave_out_the_country_and_the_bots()
    {
        Assert.Equal(
            "link go.example.com/autumn · template Autumn sale · platform ios",
            Everything.Describe(FilterReach.Installs));
        Assert.Equal(string.Empty, AnalyticsFilter.None.Describe(FilterReach.Installs));
    }

    [Fact]
    public void Without_filters_only_the_bots_are_named()
    {
        Assert.Equal("bots excluded", AnalyticsFilter.None.Describe(FilterReach.Totals));
        Assert.Equal("bots excluded", AnalyticsFilter.None.Describe(FilterReach.Clicks));
    }

    [Fact]
    public void Without_labels_the_ids_are_named()
    {
        AnalyticsFilter filter = new(LinkId, CampaignId, null, null, IncludeBots: false);

        Assert.Equal(
            "link 7319422148110589953 · template 0193a7c2-0000-7000-8000-00000000c001 · bots excluded",
            filter.Describe(FilterReach.Totals));
    }

    [Fact]
    public void Hidden_characters_in_a_label_are_shown_as_replacement_characters()
    {
        AnalyticsFilter filter = new(LinkId, CampaignId, null, null, false, "go.example.com/\u202Eautumn", "Autumn\u001b[31m");

        Assert.Equal(
            "link go.example.com/\uFFFDautumn · template Autumn\uFFFD[31m",
            filter.Describe(FilterReach.Installs));
    }
}
