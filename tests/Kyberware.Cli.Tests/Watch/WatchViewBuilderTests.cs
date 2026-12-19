using Kyberware.Cli.Analytics;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Overview;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

public sealed class WatchViewBuilderTests
{
    /// <summary>The time of the last event in the tests: 21:14:05 UTC.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 21, 14, 5, TimeSpan.Zero);

    // ---------------------------------------------------------------------------------------------
    // Subtitle and title
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(60, "Last minute · bots excluded")]
    [InlineData(900, "Last 15 minutes · bots excluded")]
    [InlineData(3600, "Last hour · bots excluded")]
    [InlineData(86_400, "Last 24 hours · bots excluded")]
    [InlineData(90, "Last 90 seconds · bots excluded")]
    public void The_subtitle_names_the_window(int seconds, string expected)
    {
        WatchView view = Build(Live(), WatchTestData.Settings(window: TimeSpan.FromSeconds(seconds)));

        Assert.Equal(expected, view.Subtitle);
    }

    [Fact]
    public void The_subtitle_says_whether_bots_are_counted()
    {
        AnalyticsFilter bots = AnalyticsFilter.None with { IncludeBots = true };

        Assert.Equal("Last minute · bots included", Build(Live(), WatchTestData.Settings(filter: bots)).Subtitle);
    }

    [Theory]
    [InlineData("link", "Last minute · link go.example.com/autumn · bots excluded")]
    [InlineData("link-id", "Last minute · link 7319422148110589953 · bots excluded")]
    [InlineData("template", "Last minute · template Autumn sale · bots excluded")]
    [InlineData("country", "Last minute · country SK (clicks only) · bots excluded")]
    [InlineData("platform", "Last minute · platform ios (not conversions) · bots excluded")]
    [InlineData("all", "Last minute · link go.example.com/autumn · template Autumn sale · country SK (clicks only) · platform ios (not conversions) · bots excluded")]
    public void The_subtitle_words_each_filter_as_stats_does(string filter, string expected)
    {
        Guid campaign = Guid.Parse("0193a7c2-0000-7000-8000-00000000c001");
        AnalyticsFilter filters = filter switch
        {
            "link" => AnalyticsFilter.None with { LinkId = "7319422148110589953", LinkLabel = "go.example.com/autumn" },
            "link-id" => AnalyticsFilter.None with { LinkId = "7319422148110589953" },
            "template" => AnalyticsFilter.None with { CampaignId = campaign, TemplateLabel = "Autumn sale" },
            "country" => AnalyticsFilter.None with { Country = "SK" },
            "platform" => AnalyticsFilter.None with { Platform = "ios" },
            _ => new AnalyticsFilter("7319422148110589953", campaign, "SK", "ios", false, "go.example.com/autumn", "Autumn sale"),
        };

        WatchView view = Build(Live(), WatchTestData.Settings(filter: filters));

        Assert.Equal(expected, view.Subtitle);
        Assert.Equal(WatchTexts.Subtitle(TimeSpan.FromMinutes(1), filters), view.Subtitle);
    }

    [Fact]
    public void A_template_name_with_a_hidden_character_shows_it_as_a_replacement()
    {
        AnalyticsFilter filters = AnalyticsFilter.None with
        {
            CampaignId = Guid.Parse("0193a7c2-0000-7000-8000-00000000c001"),
            TemplateLabel = "Autumn ‮sale",
        };

        WatchView view = Build(Live(), WatchTestData.Settings(filter: filters));

        Assert.Equal("Last minute · template Autumn �sale · bots excluded", view.Subtitle);
    }

    [Fact]
    public void The_title_names_the_version_and_the_workspace()
    {
        Assert.Equal(
            "Kyberware CLI " + CliApplication.ProductVersion + " · workspace Default",
            Build(Live(), WatchTestData.Settings()).Title);
        Assert.Equal("Kyberware CLI " + CliApplication.ProductVersion, Build(Live(), WatchTestData.Settings(workspace: null)).Title);
        Assert.Equal(
            "Kyberware CLI " + CliApplication.ProductVersion + " · workspace Acme� Corp",
            Build(Live(), WatchTestData.Settings(workspace: "Acme‮ Corp")).Title);
    }

    [Fact]
    public void The_right_of_the_title_is_the_local_time_of_the_last_event()
    {
        WatchView view = WatchViewBuilder.Build(Live(), WatchTestData.Settings(), Now, FixedTimeZone(2));

        Assert.Equal("23:14:05", view.Right);
    }

    // ---------------------------------------------------------------------------------------------
    // Numbers
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_four_numbers_are_formatted_with_their_samples_and_tones()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(1204, 23, 20, 4), Now);
        state.ApplyEvent(WatchTestData.Heartbeat(), Now);

        WatchView view = Build(state, WatchTestData.Settings());

        Assert.Equal(
            [
                new MetricView("Clicks", "1,204", [1204L, 1204L], PanelTone.Clicks, false),
                new MetricView("Installs", "23", [23L, 23L], PanelTone.Installs, false),
                new MetricView("Attributed", "20", [20L, 20L], PanelTone.Installs, false),
                new MetricView("Conversions", "4", [4L, 4L], PanelTone.Clicks, false),
            ],
            view.Metrics.ToArray(),
            MetricComparer.Instance);
    }

    [Fact]
    public void Before_a_number_exists_it_is_a_dash()
    {
        WatchView view = Build(new WatchState(), WatchTestData.Settings());

        Assert.All(view.Metrics, metric => Assert.Equal("-", metric.Value));
        Assert.Equal(string.Empty, view.Right);
    }

    [Fact]
    public void Numbers_of_a_connection_that_is_gone_are_stale()
    {
        WatchState state = Live();
        state.SetConnected(false);

        Assert.All(Build(state, WatchTestData.Settings()).Metrics, metric => Assert.True(metric.Stale));
    }

    // ---------------------------------------------------------------------------------------------
    // Rows: the texts of kyberware status
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Rows_not_read_yet_say_reading()
    {
        WatchView view = Build(Live(), WatchTestData.Settings());

        Assert.Equal(["Webhooks", "Abuse", "Domains"], view.Rows.Select(row => row.Label).ToArray());
        Assert.All(view.Rows, row => Assert.Equal("· reading", Text(row)));
        Assert.All(view.Rows, row => Assert.True(row.IsText));
    }

    [Fact]
    public void The_feed_has_no_domains_row()
    {
        WatchView view = Build(Live(), WatchTestData.Settings(panel: false));

        Assert.Equal(["Webhooks", "Abuse"], view.Rows.Select(row => row.Label).ToArray());
    }

    [Theory]
    [InlineData(false, "· this key may not see them (needs an admin or owner key with keys:read)")]
    [InlineData(true, "· your role may not see them (needs the admin or owner role)")]
    public void Webhooks_the_credential_may_not_read(bool token, string expected)
    {
        WatchState state = Live();
        state.ApplyWebhooks(WatchTestData.Forbidden<IReadOnlyList<WebhookResponse>>());

        RowView row = Row(state, token, "Webhooks");

        Assert.Equal(expected, Text(row));
        Assert.Equal(StatusText(HealthChecks.WebhooksItem(state.Webhooks!, null), token), Text(row));
    }

    [Theory]
    [InlineData(false, "· this key may not see them (needs an admin or owner key with keys:read)")]
    [InlineData(true, "· your role may not see them (needs the admin or owner role)")]
    public void Deliveries_the_credential_may_not_read(bool token, string expected)
    {
        WatchState state = WithWebhooks(WatchTestData.Webhook(WatchTestData.WebhookId));
        state.ApplyDeliveries(WatchTestData.Forbidden<IReadOnlyList<WebhookDeliveryResponse>>());

        RowView row = Row(state, token, "Webhooks");

        Assert.Equal(expected, Text(row));
        Assert.Equal(StatusText(HealthChecks.WebhooksItem(state.Webhooks!, state.Deliveries), token), Text(row));
    }

    [Theory]
    [InlineData(false, "· this key may not see them (needs a key with links:read)")]
    [InlineData(true, "· not visible to this sign-in")]
    public void Abuse_reports_the_credential_may_not_read(bool token, string expected)
    {
        WatchState state = Live();
        state.ApplyAbuseReports(WatchTestData.Forbidden<IReadOnlyList<AbuseReportDetailResponse>>());

        RowView row = Row(state, token, "Abuse");

        Assert.Equal(expected, Text(row));
        Assert.Equal(StatusText(HealthChecks.AbuseItem(state.AbuseReports!), token), Text(row));
    }

    [Theory]
    [InlineData(false, "· not visible to this key")]
    [InlineData(true, "· not visible to this sign-in")]
    public void Domains_the_credential_may_not_read(bool token, string expected)
    {
        WatchState state = Live();
        state.ApplyDomains(WatchTestData.Forbidden<IReadOnlyList<DomainResponse>>());

        RowView row = Row(state, token, "Domains");

        Assert.Equal(expected, Text(row));
        Assert.Equal("· " + AuthCommands.NotVisible, Text(Row(state, false, "Domains")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rows_the_server_does_not_report_say_so(bool token)
    {
        WatchState state = Live();
        state.ApplyWebhooks(WatchTestData.NotReported<IReadOnlyList<WebhookResponse>>());
        state.ApplyAbuseReports(WatchTestData.NotReported<IReadOnlyList<AbuseReportDetailResponse>>());
        state.ApplyDomains(WatchTestData.NotReported<IReadOnlyList<DomainResponse>>());

        WatchView view = Build(state, WatchTestData.Settings(kind: token ? CredentialKind.Token : CredentialKind.ApiKey));

        Assert.All(view.Rows, row => Assert.Equal("· this server does not report them", Text(row)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rows_that_could_not_be_read_say_why_with_an_attention_mark(bool token)
    {
        WatchState state = Live();
        state.ApplyWebhooks(WatchTestData.Failed<IReadOnlyList<WebhookResponse>>());
        state.ApplyAbuseReports(WatchTestData.Failed<IReadOnlyList<AbuseReportDetailResponse>>());
        state.ApplyDomains(WatchTestData.Failed<IReadOnlyList<DomainResponse>>());

        WatchView view = Build(state, WatchTestData.Settings(kind: token ? CredentialKind.Token : CredentialKind.ApiKey));

        string expected = "! " + OverviewTestData.FailedText;
        Assert.StartsWith("! could not be read: ", expected, StringComparison.Ordinal);
        Assert.All(view.Rows, row => Assert.Equal(expected, Text(row)));
        Assert.All(view.Rows, row => Assert.Equal(PanelTone.Attention, row.Segments[0].Tone));
    }

    [Fact]
    public void Webhooks_without_an_active_one_are_none_set_up()
    {
        WatchState state = WithWebhooks(WatchTestData.Webhook(WatchTestData.WebhookId, active: false));

        Assert.Equal("· none set up", Text(Row(state, false, "Webhooks")));
    }

    [Fact]
    public void Webhooks_wait_for_their_deliveries()
    {
        WatchState state = WithWebhooks(WatchTestData.Webhook(WatchTestData.WebhookId));

        Assert.Equal("· reading", Text(Row(state, false, "Webhooks")));
    }

    [Theory]
    [InlineData(0, "✓ 0 new reports")]
    [InlineData(1, "! 1 new report")]
    [InlineData(3, "! 3 new reports")]
    [InlineData(200, "! 200 or more new reports")]
    public void The_abuse_row_counts_the_new_reports(int count, string expected)
    {
        WatchState state = Live();
        state.ApplyAbuseReports(OverviewTestData.ReportList(count));

        Assert.Equal(expected, Text(Row(state, false, "Abuse")));
    }

    [Fact]
    public void The_domains_row_is_the_status_check()
    {
        WatchState state = Live();
        state.ApplyDomains(OverviewTestData.DomainList(WorkspaceFixtures.DomainObject()));

        Assert.Equal("✓ 1 domain passed its last check", Text(Row(state, false, "Domains")));
    }

    // ---------------------------------------------------------------------------------------------
    // Webhook segments
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_counts_show_delivered_retrying_and_given_up_with_their_tones()
    {
        WatchState state = WithDeliveries(
            Many(96, "delivered").Concat(Many(3, "pending", lastError: "refused")).Concat(Many(1, "dead")).ToArray());

        RowView row = Row(state, false, "Webhooks");

        Assert.False(row.IsText);
        Assert.Equal("✓ 96 delivered  ! 3 retrying  ✗ 1 given up  of the newest 100", Text(row));
        Assert.Equal(
            [
                new PanelSegment("✓", PanelTone.Ok),
                new PanelSegment(" 96 delivered", PanelTone.Plain),
                new PanelSegment("  ", PanelTone.Plain),
                new PanelSegment("!", PanelTone.Attention),
                new PanelSegment(" 3 retrying", PanelTone.Plain),
                new PanelSegment("  ", PanelTone.Plain),
                new PanelSegment("✗", PanelTone.Failed),
                new PanelSegment(" 1 given up", PanelTone.Plain),
                new PanelSegment("  ", PanelTone.Plain, Optional: true),
                new PanelSegment("of the newest 100", PanelTone.Dim, Optional: true),
            ],
            row.Segments.ToArray());
    }

    [Fact]
    public void A_count_of_zero_is_dim_as_a_whole()
    {
        WatchState state = WithDeliveries(Many(2, "delivered"));

        RowView row = Row(state, false, "Webhooks");

        Assert.Equal("✓ 2 delivered  ! 0 retrying  ✗ 0 given up", Text(row));
        Assert.Equal(new PanelSegment("!", PanelTone.Dim), row.Segments[3]);
        Assert.Equal(new PanelSegment(" 0 retrying", PanelTone.Dim), row.Segments[4]);
        Assert.Equal(new PanelSegment("✗", PanelTone.Dim), row.Segments[6]);
    }

    [Fact]
    public void Waiting_and_failed_show_only_above_zero_and_are_optional()
    {
        WatchState state = WithDeliveries([.. Many(1, "pending"), .. Many(2, "failed")]);

        RowView row = Row(state, false, "Webhooks");

        Assert.Equal("✓ 0 delivered  ! 0 retrying  ✗ 0 given up  · 1 waiting  ✗ 2 failed", Text(row));
        Assert.All(row.Segments.Skip(8), segment => Assert.True(segment.Optional));
        Assert.All(row.Segments.Take(8), segment => Assert.False(segment.Optional));
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    public void The_note_shows_only_for_a_full_page(int returned, bool note)
    {
        WatchState state = WithDeliveries(Many(returned, "delivered"));

        Assert.Equal(note, Text(Row(state, false, "Webhooks")).EndsWith("of the newest 100", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_deliveries_of_active_webhooks_are_counted()
    {
        WatchState state = WithWebhooks(
            WatchTestData.Webhook(WatchTestData.WebhookId),
            WatchTestData.Webhook(WatchTestData.OtherWebhookId, active: false));
        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>(
        [
            WatchTestData.Delivery(1, "dead", Now, webhook: WatchTestData.OtherWebhookId),
            WatchTestData.Delivery(2, "delivered", Now),
        ]));

        Assert.Equal("✓ 1 delivered  ! 0 retrying  ✗ 0 given up", Text(Row(state, false, "Webhooks")));
    }

    // ---------------------------------------------------------------------------------------------
    // Recent deliveries
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Each_state_has_its_mark_code_and_detail()
    {
        DateTimeOffset at = Now - TimeSpan.FromSeconds(7);
        WatchState state = WithDeliveries(
        [
            WatchTestData.Delivery(1, "delivered", at, code: 200),
            WatchTestData.Delivery(2, "pending", at, lastError: "refused", code: 503, nextAttemptAt: Now + TimeSpan.FromSeconds(4)),
            WatchTestData.Delivery(3, "pending", at, lastError: "refused"),
            WatchTestData.Delivery(4, "pending", at),
            WatchTestData.Delivery(5, "failed", at, code: 410, eventType: "link.quarantined"),
            WatchTestData.Delivery(6, "dead", at, code: 500),
            WatchTestData.Delivery(7, "queued", at),
        ]);

        IReadOnlyList<DeliveryLineView> lines = Build(state, WatchTestData.Settings()).Deliveries!;

        Assert.Equal(
            [
                new DeliveryLineView("21:13:58", ChecklistMark.Done, "200", "attribution.created", null, null),
                new DeliveryLineView("21:13:58", ChecklistMark.Attention, "503", "attribution.created", null, "retrying, next try 21:14:09"),
                new DeliveryLineView("21:13:58", ChecklistMark.Attention, "-", "attribution.created", null, "retrying"),
                new DeliveryLineView("21:13:58", ChecklistMark.Open, "-", "attribution.created", null, "waiting"),
                new DeliveryLineView("21:13:58", ChecklistMark.Failed, "410", "link.quarantined", null, "failed"),
            ],
            lines.ToArray());
    }

    [Fact]
    public void Given_up_and_unknown_states_have_their_marks()
    {
        WatchState state = WithDeliveries(
        [
            WatchTestData.Delivery(6, "dead", Now, code: 500),
            WatchTestData.Delivery(7, "queued\u001b[2J", Now),
        ]);

        IReadOnlyList<DeliveryLineView> lines = Build(state, WatchTestData.Settings()).Deliveries!;

        Assert.Equal(ChecklistMark.Failed, lines[0].Mark);
        Assert.Equal("given up", lines[0].Detail);
        Assert.Equal(ChecklistMark.Open, lines[1].Mark);
        Assert.Equal("queued�[2J", lines[1].Detail);
    }

    [Fact]
    public void At_most_5_lines_newest_first_as_returned()
    {
        WatchState state = WithDeliveries(
            [.. Enumerable.Range(1, 8).Select(number => WatchTestData.Delivery(number, "delivered", Now - TimeSpan.FromSeconds(number), code: 200))]);

        IReadOnlyList<DeliveryLineView> lines = Build(state, WatchTestData.Settings()).Deliveries!;

        Assert.Equal(["21:14:04", "21:14:03", "21:14:02", "21:14:01", "21:14:00"], lines.Select(line => line.Time).ToArray());
    }

    [Fact]
    public void A_time_of_another_day_shows_its_date()
    {
        WatchState state = WithDeliveries(
        [
            WatchTestData.Delivery(
                1,
                "pending",
                Now - TimeSpan.FromDays(1),
                lastError: "refused",
                nextAttemptAt: Now + TimeSpan.FromHours(12)),
        ]);

        DeliveryLineView line = Assert.Single(Build(state, WatchTestData.Settings()).Deliveries!);

        Assert.Equal("2026-12-04 21:14", line.Time);
        Assert.Equal("retrying, next try 2026-12-06 09:14", line.Detail);
    }

    [Fact]
    public void The_host_shows_only_when_the_lines_belong_to_several_webhooks()
    {
        WatchState state = WithWebhooks(
            WatchTestData.Webhook(WatchTestData.WebhookId),
            WatchTestData.Webhook(WatchTestData.OtherWebhookId, url: WatchTestData.OtherWebhookUrl));
        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>(
        [
            WatchTestData.Delivery(1, "delivered", Now, code: 200),
            WatchTestData.Delivery(2, "delivered", Now, code: 200, webhook: WatchTestData.OtherWebhookId),
            WatchTestData.Delivery(3, "delivered", Now, code: 200, webhook: WatchTestData.UnknownWebhookId),
        ]));

        IReadOnlyList<DeliveryLineView> lines = Build(state, WatchTestData.Settings()).Deliveries!;

        Assert.Equal(
            ["hooks.example.com", "alerts.example.org", ShortId.Of(WatchTestData.UnknownWebhookId)],
            lines.Select(line => line.Host).ToArray());
        Assert.Equal("0000b0ff", lines[2].Host);
    }

    [Fact]
    public void One_webhook_shows_no_host()
    {
        WatchState state = WithDeliveries([WatchTestData.Delivery(1, "delivered", Now), WatchTestData.Delivery(2, "dead", Now)]);

        Assert.All(Build(state, WatchTestData.Settings()).Deliveries!, line => Assert.Null(line.Host));
    }

    [Fact]
    public void Deliveries_that_were_not_read_show_no_section_and_an_empty_list_shows_one()
    {
        WatchState state = WithWebhooks(WatchTestData.Webhook(WatchTestData.WebhookId));
        Assert.Null(Build(state, WatchTestData.Settings()).Deliveries);

        state.ApplyDeliveries(WatchTestData.Failed<IReadOnlyList<WebhookDeliveryResponse>>());
        Assert.Null(Build(state, WatchTestData.Settings()).Deliveries);

        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>([]));
        Assert.Empty(Build(state, WatchTestData.Settings()).Deliveries!);
    }

    // ---------------------------------------------------------------------------------------------
    // Notice, footer, pause
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_notice_and_the_footer_are_shown()
    {
        WatchState state = Live();
        WatchNotice notice = new(true, "The server answered HTTP 503. Trying again at 21:14:09.", null);
        state.SetNotice(notice);

        WatchView view = Build(state, WatchTestData.Settings(interval: TimeSpan.FromSeconds(30)));

        Assert.Equal(notice, view.Notice);
        Assert.Equal("q quit · p pause · every 30 s", view.Footer);
        Assert.Equal(WatchTestData.ServerName, view.Server);
    }

    [Fact]
    public void A_paused_panel_shows_the_frozen_view_until_it_resumes()
    {
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        state.TogglePause(Build(state, settings));
        state.ApplyEvent(WatchTestData.Snapshot(clicks: 999), Now + TimeSpan.FromSeconds(5));

        WatchView paused = Build(state, settings);

        Assert.Equal("184", paused.Metrics[0].Value);
        Assert.Equal("paused 21:14:05", paused.Right);
        Assert.Equal("q quit · p resume · paused", paused.Footer);

        state.TogglePause(paused);
        WatchView live = Build(state, settings);

        Assert.Equal("999", live.Metrics[0].Value);
        Assert.Equal("21:14:10", live.Right);
        Assert.Equal("q quit · p pause · every 5 s", live.Footer);
    }

    private static WatchState Live()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), Now);
        return state;
    }

    private static WatchState WithWebhooks(params WebhookResponse[] webhooks)
    {
        WatchState state = Live();
        state.ApplyWebhooks(WatchTestData.Read<IReadOnlyList<WebhookResponse>>(webhooks));
        return state;
    }

    private static WatchState WithDeliveries(WebhookDeliveryResponse[] deliveries)
    {
        WatchState state = WithWebhooks(WatchTestData.Webhook(WatchTestData.WebhookId));
        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>(deliveries));
        return state;
    }

    private static WebhookDeliveryResponse[] Many(int count, string status, string? lastError = null) =>
        [.. Enumerable.Range(1, count).Select(number => WatchTestData.Delivery(number, status, Now, lastError: lastError))];

    private static WatchView Build(WatchState state, WatchSettings settings) =>
        WatchViewBuilder.Build(state, settings, Now, TimeZoneInfo.Utc);

    private static RowView Row(WatchState state, bool token, string label) =>
        Build(state, WatchTestData.Settings(kind: token ? CredentialKind.Token : CredentialKind.ApiKey))
            .Rows.Single(row => row.Label == label);

    /// <summary>A row as the panel shows it: the mark, a space and the text of a text row; the segments of the others.</summary>
    private static string Text(RowView row) =>
        row.IsText
            ? row.Segments[0].Text + " " + string.Concat(row.Segments.Skip(1).Select(segment => segment.Text))
            : string.Concat(row.Segments.Select(segment => segment.Text));

    /// <summary>The mark and text <c>kyberware status</c> shows for an item.</summary>
    private static string StatusText(StatusItem item, bool token)
    {
        StatusItem worded = StatusItemWording.ForCredential(item, token ? CredentialKind.Token : CredentialKind.ApiKey);
        string mark = StatusItemView.MarkOf(worded.State) switch
        {
            ChecklistMark.Done => "✓",
            ChecklistMark.Attention => "!",
            ChecklistMark.Failed => "✗",
            _ => "·",
        };
        return mark + " " + worded.Summary;
    }

    private static TimeZoneInfo FixedTimeZone(int hours) =>
        TimeZoneInfo.CreateCustomTimeZone("Test/Fixed", TimeSpan.FromHours(hours), "Test", "Test");

    /// <summary>Compares metric views by value, their samples element by element.</summary>
    private sealed class MetricComparer : IEqualityComparer<MetricView>
    {
        public static readonly MetricComparer Instance = new();

        public bool Equals(MetricView? x, MetricView? y) =>
            x is not null && y is not null
            && x.Label == y.Label
            && x.Value == y.Value
            && x.Samples.SequenceEqual(y.Samples)
            && x.SparklineTone == y.SparklineTone
            && x.Stale == y.Stale;

        public int GetHashCode(MetricView obj) => obj.Label.GetHashCode(StringComparison.Ordinal);
    }
}
