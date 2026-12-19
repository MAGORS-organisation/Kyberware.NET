using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Overview;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

public sealed class WatchPanelTests
{
    /// <summary>The time of the last event: 21:14:05 UTC.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 21, 14, 5, TimeSpan.Zero);

    /// <summary>
    /// The example of the spec (§1.6) at 80 columns. The sparklines are those of the example view's samples: the
    /// spec's drawing is illustrative, and its clicks line has no lowest tick although every sparkline has one.
    /// </summary>
    private static readonly string[] Example80 =
    [
        "╭─ Kyberware CLI 1.0.0-a1 · workspace Default ───────────────────── 21:14:05 ─╮",
        "│ Last minute · bots excluded                                                 │",
        "│                                                                             │",
        "│ Clicks             184   ▁▂▃▄▅▆▇█                                           │",
        "│ Installs            23   ▁▂▃▄▅▆▇█                                           │",
        "│ Attributed          20   ▁▂▃▄▅▆▇█                                           │",
        "│ Conversions          4   ▄▄▄▄▄▄▄▄                                           │",
        "│                                                                             │",
        "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  of the newest 100  │",
        "│ Abuse        ✓ 0 new reports                                                │",
        "│ Domains      ✓ 1 domain passed its last check                               │",
        "│                                                                             │",
        "│ Recent deliveries                                                           │",
        "│   21:13:58  ✓ 200  attribution.created                                      │",
        "│   21:13:41  ✓ 200  attribution.created                                      │",
        "│   21:12:09  ! 503  attribution.created  retrying, next try 21:14:09         │",
        "╰─ q quit · p pause · every 5 s ────────────────────── kyberware.example.com ─╯",
    ];

    [Fact]
    public void The_example_of_the_spec_is_drawn_exactly_at_80_columns()
    {
        Assert.Equal(Example80, Render(ExampleView(), 80, 17));
    }

    [Fact]
    public void The_example_without_its_sparklines_is_the_spec_drawing_itself()
    {
        string[] spec =
        [
            "╭─ Kyberware CLI 1.0.0-a1 · workspace Default ───────────────────── 21:14:05 ─╮",
            "│ Last minute · bots excluded                                                 │",
            "│                                                                             │",
            "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  of the newest 100  │",
            "│ Abuse        ✓ 0 new reports                                                │",
            "│ Domains      ✓ 1 domain passed its last check                               │",
            "│                                                                             │",
            "│ Recent deliveries                                                           │",
            "│   21:13:58  ✓ 200  attribution.created                                      │",
            "│   21:13:41  ✓ 200  attribution.created                                      │",
            "│   21:12:09  ! 503  attribution.created  retrying, next try 21:14:09         │",
            "╰─ q quit · p pause · every 5 s ────────────────────── kyberware.example.com ─╯",
        ];

        string[] drawn = Render(ExampleView(), 80, 17);

        string[] kept = [.. drawn[..3], .. drawn[8..]];
        Assert.Equal(spec, kept);
    }

    [Fact]
    public void The_tones_follow_the_spec()
    {
        IReadOnlyList<PanelLine> lines = WatchPanel.Render(ExampleView(), new PanelSize(80, 17), ChartGlyphs.Full);

        Assert.Equal(new PanelSegment("╭─ ", PanelTone.Dim), lines[0].Segments[0]);
        Assert.Equal(new PanelSegment("Kyberware CLI 1.0.0-a1 · workspace Default", PanelTone.Bold), lines[0].Segments[1]);
        Assert.Equal(new PanelSegment("21:14:05", PanelTone.Dim), lines[0].Segments[3]);
        Assert.Contains(new PanelSegment("Last minute · bots excluded", PanelTone.Dim), lines[1].Segments);
        Assert.Contains(new PanelSegment("▁▂▃▄▅▆▇█", PanelTone.Clicks), lines[3].Segments);
        Assert.Contains(new PanelSegment("▁▂▃▄▅▆▇█", PanelTone.Installs), lines[4].Segments);
        Assert.Contains(new PanelSegment("▁▂▃▄▅▆▇█", PanelTone.Installs), lines[5].Segments);
        Assert.Contains(new PanelSegment("▄▄▄▄▄▄▄▄", PanelTone.Clicks), lines[6].Segments);
        Assert.Contains(new PanelSegment("✓", PanelTone.Ok), lines[8].Segments);
        Assert.Contains(new PanelSegment("!", PanelTone.Attention), lines[8].Segments);
        Assert.Contains(new PanelSegment("✗", PanelTone.Failed), lines[8].Segments);
        Assert.Contains(new PanelSegment("of the newest 100", PanelTone.Dim, Optional: true), lines[8].Segments);
        Assert.Contains(new PanelSegment("Recent deliveries", PanelTone.Bold), lines[12].Segments);
        Assert.Contains(new PanelSegment("21:13:58", PanelTone.Dim), lines[13].Segments);
        Assert.Contains(new PanelSegment("retrying, next try 21:14:09", PanelTone.Dim), lines[15].Segments);
        Assert.All(lines[16].Segments, segment => Assert.Equal(PanelTone.Dim, segment.Tone));
    }

    [Fact]
    public void Stale_numbers_and_their_sparklines_are_dim()
    {
        WatchView view = ExampleView();
        view = view with { Metrics = [.. view.Metrics.Select(metric => metric with { Stale = true })] };

        IReadOnlyList<PanelLine> lines = WatchPanel.Render(view, new PanelSize(80, 17), ChartGlyphs.Full);

        Assert.Contains(new PanelSegment("      184", PanelTone.Dim), lines[3].Segments);
        Assert.Contains(new PanelSegment("▁▂▃▄▅▆▇█", PanelTone.Dim), lines[3].Segments);
    }

    [Fact]
    public void At_61_columns_the_note_goes_and_long_lines_are_clipped()
    {
        Assert.Equal(
            [
                "╭─ Kyberware CLI 1.0.0-a1 · workspace Default ── 21:14:05 ─╮",
                "│ Last minute · bots excluded                              │",
                "│                                                          │",
                "│ Clicks             184   ▁▂▃▄▅▆▇█                        │",
                "│ Installs            23   ▁▂▃▄▅▆▇█                        │",
                "│ Attributed          20   ▁▂▃▄▅▆▇█                        │",
                "│ Conversions          4   ▄▄▄▄▄▄▄▄                        │",
                "│                                                          │",
                "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  │",
                "│ Abuse        ✓ 0 new reports                             │",
                "│ Domains      ✓ 1 domain passed its last check            │",
                "│                                                          │",
                "│ Recent deliveries                                        │",
                "│   21:13:58  ✓ 200  attribution.created                   │",
                "│   21:13:41  ✓ 200  attribution.created                   │",
                "│   21:12:09  ! 503  attribution.created  retrying, next … │",
                "╰─ q quit · p pause · every 5 s ─── kyberware.example.com ─╯",
            ],
            Render(ExampleView(), 61, 17));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(140)]
    [InlineData(1_000_000)]
    public void A_wide_terminal_gets_a_box_of_100_columns(int width)
    {
        string[] lines = Render(ExampleView(), width, 17);

        Assert.Equal(
            "╭─ Kyberware CLI 1.0.0-a1 · workspace Default ────────────────────────────────────────── 21:14:05 ─╮",
            lines[0]);
        Assert.Equal(
            "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  of the newest 100                       │",
            lines[8]);
        Assert.Equal(
            "╰─ q quit · p pause · every 5 s ─────────────────────────────────────────── kyberware.example.com ─╯",
            lines[^1]);
        Assert.All(lines, line => Assert.Equal(WatchPanel.MaxBoxWidth, WatchPanel.Cells(line)));
    }

    [Fact]
    public void At_13_rows_there_is_no_section()
    {
        string[] lines = Render(ExampleView(), 80, 13);

        Assert.Equal([.. Example80[..11], Example80[^1]], lines);
    }

    [Fact]
    public void At_15_rows_the_section_has_one_line()
    {
        string[] lines = Render(ExampleView(), 80, 15);

        Assert.Equal([.. Example80[..14], Example80[^1]], lines);
    }

    [Fact]
    public void At_30_rows_the_section_has_five_lines()
    {
        string[] lines = Render(ExampleView(), 80, 30);

        Assert.Equal(19, lines.Length);
        Assert.Equal(Example80[..16], lines[..16]);
        Assert.Equal(
            [
                "│   21:00:00  ✓ -    attribution.created                                      │",
                "│   21:00:00  ✓ -    attribution.created                                      │",
            ],
            lines[16..18]);
    }

    [Fact]
    public void A_notice_takes_a_row_above_the_bottom_line()
    {
        WatchView view = ExampleView() with
        {
            Notice = new WatchNotice(true, "The server answered HTTP 503. Trying again at 21:14:09.", null),
        };

        string[] lines = Render(view, 80, 17);

        Assert.Equal(
            [
                .. Example80[..15],
                "│ ! The server answered HTTP 503. Trying again at 21:14:09.                   │",
                Example80[^1],
            ],
            lines);
    }

    [Fact]
    public void A_client_notice_has_the_dim_dot()
    {
        WatchView view = ExampleView() with
        {
            Notice = new WatchNotice(false, "Waiting 30 seconds before trying again (the server's rate limit was reached).", null),
        };

        IReadOnlyList<PanelLine> lines = WatchPanel.Render(view, new PanelSize(80, 17), ChartGlyphs.Full);

        Assert.Equal(new PanelSegment("·", PanelTone.Dim), lines[^2].Segments[1]);
        Assert.StartsWith("│ · Waiting 30 seconds before trying again", lines[^2].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60, 20, "Make the window larger to see the live panel: at least 61 …")]
    [InlineData(80, 12, "Make the window larger to see the live panel: at least 61 columns and 13 rows.")]
    [InlineData(40, 5, "Make the window larger to see the live…")]
    public void A_small_window_gets_two_lines(int width, int height, string first)
    {
        Assert.Equal([first, "Press q to quit."], Render(ExampleView(), width, height));
    }

    [Fact]
    public void The_server_goes_when_the_bottom_line_is_too_narrow()
    {
        WatchView view = ExampleView() with { Server = "kyberware.very-long-subdomain.example.com" };

        Assert.Equal("╰─ q quit · p pause · every 5 s ───────────────────────────╯", Render(view, 61, 17)[^1]);
    }

    [Fact]
    public void A_long_title_is_clipped_by_cell_width_without_splitting_a_wide_character()
    {
        WatchView view = ExampleView() with { Title = "Kyberware CLI 1.0.0-a1 · workspace 工作区工作区工作区工作区" };

        string top = Render(view, 61, 17)[0];

        Assert.Equal("╭─ Kyberware CLI 1.0.0-a1 · workspace 工作区… ── 21:14:05 ─╮", top);
        Assert.Equal(60, WatchPanel.Cells(top));
    }

    [Fact]
    public void A_wide_character_that_does_not_fit_is_left_out_whole()
    {
        Assert.Equal("ab…", WatchPanel.Clip("ab工作", 4));
        Assert.Equal("ab工…", WatchPanel.Clip("ab工作", 5));
        Assert.Equal("ab工作", WatchPanel.Clip("ab工作", 6));
        Assert.Equal(string.Empty, WatchPanel.Clip("ab", 0));
    }

    [Theory]
    [InlineData(61, 31)]
    [InlineData(80, 50)]
    [InlineData(140, 60)]
    public void The_sparkline_takes_the_room_up_to_60_cells(int width, int cells)
    {
        IReadOnlyList<long> samples = [.. Enumerable.Range(0, 120).Select(value => (long)value)];
        WatchView view = ExampleView();
        view = view with { Metrics = [.. view.Metrics.Select(metric => metric with { Samples = samples })] };

        IReadOnlyList<PanelLine> lines = WatchPanel.Render(view, new PanelSize(width, 17), ChartGlyphs.Full);

        PanelSegment sparkline = lines[3].Segments.Single(segment => segment.Tone == PanelTone.Clicks);
        Assert.Equal(cells, sparkline.Text.Length);
        Assert.Equal(UnicodeChart.Sparkline(samples, cells), sparkline.Text);
    }

    [Fact]
    public void Without_samples_there_is_no_sparkline()
    {
        WatchView view = ExampleView();
        view = view with { Metrics = [.. view.Metrics.Select(metric => metric with { Value = "-", Samples = [] })] };

        string[] lines = Render(view, 80, 17);

        Assert.Equal("│ " + "Clicks" + new string(' ', 15) + "-" + new string(' ', 53) + " │", lines[3]);
    }

    [Fact]
    public void The_api_key_webhooks_text_wraps_at_a_space_and_takes_a_delivery_line()
    {
        WatchView view = WithRow(ExampleView(), 0, KeysRow());

        string[] lines = Render(view, 80, 17);

        Assert.Equal(
            [
                .. Example80[..8],
                "│ Webhooks     · this key may not see them (needs an admin or owner key with  │",
                "│                keys:read)                                                   │",
                .. Example80[9..15],
                Example80[^1],
            ],
            lines);
    }

    [Fact]
    public void The_same_text_is_clipped_to_one_line_when_the_height_has_no_room()
    {
        WatchView view = WithRow(ExampleView(), 0, KeysRow()) with
        {
            Notice = new WatchNotice(true, "The server answered HTTP 503. Trying again at 21:14:09.", null),
        };

        string[] lines = Render(view, 80, 13);

        Assert.Equal(13, lines.Length);
        Assert.Equal("│ Webhooks     · this key may not see them (needs an admin or owner key with… │", lines[8]);
        Assert.Equal("│ Abuse        ✓ 0 new reports                                                │", lines[9]);
    }

    [Fact]
    public void A_text_longer_than_two_lines_is_clipped_on_the_second()
    {
        RowView row = new(
            "Abuse",
            [
                new PanelSegment("!", PanelTone.Attention),
                new PanelSegment(
                    "could not be read: The Kyberware server failed while handling the request, and then it failed again, "
                        + "and again, and once more for good measure until the end.",
                    PanelTone.Plain),
            ],
            IsText: true);

        string[] lines = Render(WithRow(ExampleView(), 1, row), 80, 17);

        Assert.Equal("│ Abuse        ! could not be read: The Kyberware server failed while         │", lines[9]);
        Assert.Equal("│                handling the request, and then it failed again, and again, … │", lines[10]);
        Assert.Equal("│ Domains      ✓ 1 domain passed its last check                               │", lines[11]);
        Assert.Equal(17, lines.Length);
    }

    [Fact]
    public void A_text_without_a_space_is_broken_at_the_cell_limit()
    {
        RowView row = new("Abuse", [new PanelSegment("!", PanelTone.Attention), new PanelSegment(new string('x', 70), PanelTone.Plain)], IsText: true);

        string[] lines = Render(WithRow(ExampleView(), 1, row), 80, 17);

        Assert.Equal("│ Abuse        ! " + new string('x', 60) + " │", lines[9]);
        Assert.Equal("│ " + new string(' ', 15) + new string('x', 10) + new string(' ', 50) + " │", lines[10]);
    }

    [Theory]
    [InlineData(61, "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  │")]
    [InlineData(80, "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  · 2 waiting        │")]
    [InlineData(140, "│ Webhooks     ✓ 96 delivered  ! 3 retrying  ✗ 1 given up  · 2 waiting  ✗ 1 failed                 │")]
    public void A_row_of_units_drops_optional_units_from_the_right_and_never_wraps(int width, string expected)
    {
        RowView row = new(
            "Webhooks",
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
                new PanelSegment("·", PanelTone.Dim, Optional: true),
                new PanelSegment(" 2 waiting", PanelTone.Plain, Optional: true),
                new PanelSegment("  ", PanelTone.Plain, Optional: true),
                new PanelSegment("✗", PanelTone.Failed, Optional: true),
                new PanelSegment(" 1 failed", PanelTone.Plain, Optional: true),
                new PanelSegment("  ", PanelTone.Plain, Optional: true),
                new PanelSegment("of the newest 100", PanelTone.Dim, Optional: true),
            ],
            IsText: false);

        string[] lines = Render(WithRow(ExampleView(), 0, row), width, 17);

        Assert.Equal(expected, lines[8]);
        Assert.Equal(Render(ExampleView(), width, 17).Length, lines.Length);
    }

    [Fact]
    public void Lines_of_several_webhooks_show_their_hosts()
    {
        WatchView view = ExampleView() with
        {
            Deliveries =
            [
                new DeliveryLineView("21:13:58", ChecklistMark.Done, "200", "attribution.created", "hooks.example.com", null),
                new DeliveryLineView("21:13:41", ChecklistMark.Failed, "500", "domain.verification_failed", "alerts.example.org", "given up"),
                new DeliveryLineView("21:12:09", ChecklistMark.Attention, "503", "attribution.created", "0000b0ff", "retrying, next try 21:14:09"),
            ],
        };

        string[] lines = Render(view, 101, 17);

        Assert.Equal(
            [
                "│   21:13:58  ✓ 200  attribution.created         hooks.example.com                                 │",
                "│   21:13:41  ✗ 500  domain.verification_failed  alerts.example.org  given up                      │",
                "│   21:12:09  ! 503  attribution.created         0000b0ff            retrying, next try 21:14:09   │",
            ],
            lines[13..16]);
    }

    [Fact]
    public void An_empty_delivery_list_shows_none_yet()
    {
        string[] lines = Render(ExampleView() with { Deliveries = [] }, 80, 17);

        Assert.Equal(
            [
                .. Example80[..13],
                "│ " + "  none yet".PadRight(75) + " │",
                Example80[^1],
            ],
            lines);
    }

    [Theory]
    [InlineData(61, 13)]
    [InlineData(61, 40)]
    [InlineData(80, 17)]
    [InlineData(99, 24)]
    [InlineData(100, 17)]
    [InlineData(101, 17)]
    [InlineData(250, 60)]
    public void Nothing_ever_reaches_the_last_terminal_column(int width, int height)
    {
        WatchView[] views =
        [
            ExampleView(),
            WithRow(ExampleView(), 0, KeysRow()),
            ExampleView() with { Title = "Kyberware CLI 1.0.0-a1 · workspace 工作区工作区工作区工作区工作区工作区工作区工作区" },
            ExampleView() with { Notice = new WatchNotice(true, new string('n', 300), null) },
        ];

        foreach (WatchView view in views)
        {
            IReadOnlyList<PanelLine> lines = WatchPanel.Render(view, new PanelSize(width, height), ChartGlyphs.Full);
            Assert.True(lines.Count <= height, "The panel has more lines than the terminal has rows.");
            Assert.All(lines, line => Assert.Equal(Math.Min(width - 1, WatchPanel.MaxBoxWidth), WatchPanel.Cells(line.Text)));
        }
    }

    [Fact]
    public void Server_values_cannot_move_the_cursor()
    {
        WatchView view = ExampleView() with
        {
            Notice = new WatchNotice(true, "Bad\u001b[2J\r\nnews", null),
        };

        string notice = Render(view, 80, 17)[^2];

        Assert.DoesNotContain('\u001b', notice);
        Assert.DoesNotContain('\n', notice);
        Assert.StartsWith("│ ! Bad�[2J��news", notice, StringComparison.Ordinal);
    }

    /// <summary>
    /// The view of the spec example, built from a session's state: eight snapshots that end with 184, 23, 20 and 4 at
    /// 21:14:05, 100 deliveries (96 delivered, 3 retrying, 1 given up), no new abuse report and one domain that passed.
    /// The title is the spec's, whatever the version of the test build.
    /// </summary>
    internal static WatchView ExampleView()
    {
        WatchState state = new();
        for (int i = 0; i < 8; i++)
        {
            state.ApplyEvent(WatchTestData.Snapshot(177 + i, 16 + i, 13 + i, 4), Now - TimeSpan.FromSeconds(7 - i));
        }

        state.ApplyWebhooks(WatchTestData.Read<IReadOnlyList<WebhookResponse>>([WatchTestData.Webhook(WatchTestData.WebhookId)]));
        DateTimeOffset earlier = new(2026, 12, 5, 21, 0, 0, TimeSpan.Zero);
        List<WebhookDeliveryResponse> deliveries =
        [
            WatchTestData.Delivery(1, "delivered", new DateTimeOffset(2026, 12, 5, 21, 13, 58, TimeSpan.Zero), code: 200),
            WatchTestData.Delivery(2, "delivered", new DateTimeOffset(2026, 12, 5, 21, 13, 41, TimeSpan.Zero), code: 200),
            WatchTestData.Delivery(
                3,
                "pending",
                new DateTimeOffset(2026, 12, 5, 21, 12, 9, TimeSpan.Zero),
                lastError: "The endpoint answered with HTTP status 503.",
                code: 503,
                nextAttemptAt: new DateTimeOffset(2026, 12, 5, 21, 14, 9, TimeSpan.Zero)),
        ];
        deliveries.AddRange(Enumerable.Range(4, 94).Select(number => WatchTestData.Delivery(number, "delivered", earlier)));
        deliveries.AddRange(Enumerable.Range(98, 2).Select(number => WatchTestData.Delivery(number, "pending", earlier, lastError: "refused")));
        deliveries.Add(WatchTestData.Delivery(100, "dead", earlier, lastError: "refused"));
        state.ApplyDeliveries(WatchTestData.Read<IReadOnlyList<WebhookDeliveryResponse>>(deliveries));
        state.ApplyAbuseReports(OverviewTestData.ReportList(0));
        state.ApplyDomains(OverviewTestData.DomainList(WorkspaceFixtures.DomainObject()));

        WatchView view = WatchViewBuilder.Build(state, WatchTestData.Settings(), Now, TimeZoneInfo.Utc);
        return view with { Title = "Kyberware CLI 1.0.0-a1 · workspace Default" };
    }

    private static string[] Render(WatchView view, int width, int height) =>
        [.. WatchPanel.Render(view, new PanelSize(width, height), ChartGlyphs.Full).Select(line => line.Text)];

    private static RowView KeysRow() =>
        new("Webhooks", [new PanelSegment("·", PanelTone.Dim), new PanelSegment(HealthChecks.KeysReadText, PanelTone.Plain)], IsText: true);

    private static WatchView WithRow(WatchView view, int index, RowView row)
    {
        List<RowView> rows = [.. view.Rows];
        rows[index] = row;
        return view with { Rows = rows };
    }
}
