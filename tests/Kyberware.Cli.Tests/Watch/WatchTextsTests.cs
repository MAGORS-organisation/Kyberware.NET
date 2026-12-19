using Kyberware.Cli.Analytics;
using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class WatchTextsTests
{
    [Fact]
    public void The_refusals_of_the_panel_are_those_of_the_spec()
    {
        Assert.Equal("`kyberware watch` draws a live panel, and standard output is not a terminal.", WatchTexts.OutputNotTerminal);
        Assert.Equal("For a feed that scripts can read, run `kyberware watch --json`.", WatchTexts.OutputNotTerminalHint);
        Assert.Equal("`kyberware watch` draws a live panel, and standard input is not a terminal.", WatchTexts.InputNotTerminal);
        Assert.Equal(
            "Run it with standard input from the terminal, or run `kyberware watch --json` for a feed that scripts can read.",
            WatchTexts.InputNotTerminalHint);
        Assert.Equal("This terminal cannot draw the live panel: it does not support cursor movement.", WatchTexts.NoCursorMovement);
        Assert.Equal("Use another terminal, or run `kyberware watch --json` for a feed of lines.", WatchTexts.NoCursorMovementHint);
        Assert.Equal(
            "This terminal cannot draw the live panel: TERM is not set, so the terminal type is not known.",
            WatchTexts.TermNotSet);
        Assert.Equal(
            "Set TERM to the type of your terminal, for example xterm-256color, or run `kyberware watch --json` for a feed of lines.",
            WatchTexts.TermNotSetHint);
    }

    [Theory]
    [InlineData(600, "Stopped after 10 minutes, as --stop-after asked.")]
    [InlineData(30, "Stopped after 30 seconds, as --stop-after asked.")]
    [InlineData(28_800, "Stopped after 8 hours, as --stop-after asked.")]
    [InlineData(172_800, "Stopped after 2 days, as --stop-after asked.")]
    public void The_stop_after_line_names_the_duration(int seconds, string expected)
    {
        Assert.Equal(expected, WatchTexts.StoppedAfter(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void A_terminal_that_cannot_be_written_is_e9_without_the_final_period_of_the_reason()
    {
        Assert.Equal("Cannot write to the terminal: Broken pipe.", WatchTexts.TerminalWriteFailed(new IOException("Broken pipe.")));
        Assert.Equal("Cannot write to the terminal: Bad�handle.", WatchTexts.TerminalWriteFailed(new IOException("Bad\u001bhandle")));
        Assert.Equal("Run the command again in a terminal.", WatchTexts.TerminalWriteFailedHint);
    }

    [Fact]
    public void The_notice_reasons_are_those_of_the_spec()
    {
        Assert.Equal("Too many live statistics streams are open for this workspace.", WatchTexts.TooManyStreams);
        Assert.Equal("The server's rate limit was reached.", WatchTexts.RateLimitReason);
        Assert.Equal("The server answered HTTP 408.", WatchTexts.ServerAnswered(408));
        Assert.Equal("The live stream broke off.", WatchTexts.BrokeOffReason);
        Assert.Equal("The server closed the live stream.", WatchTexts.ClosedReason);
        Assert.Equal("No news from the server for 21 seconds.", WatchTexts.Stalled(TimeSpan.FromSeconds(21)));
        Assert.Equal(
            "The server answered HTTP 503. Trying again at 21:14:09.",
            WatchTexts.TryAgain("The server answered HTTP 503.", new DateTimeOffset(2026, 12, 5, 20, 14, 9, TimeSpan.Zero), FixedZone(1)));
    }

    [Fact]
    public void The_media_type_of_e5_is_shown_visibly()
    {
        Assert.Equal(
            "The server answered the live statistics request with text/html, not with an event stream.",
            WatchTexts.NotEventStream("text/html"));
        Assert.Equal(
            "The server answered the live statistics request with no content type, not with an event stream.",
            WatchTexts.NotEventStream(null));
        Assert.Equal(
            "The server answered the live statistics request with text/�html, not with an event stream.",
            WatchTexts.NotEventStream("text/‮html"));
    }

    [Theory]
    [InlineData(60, "minute")]
    [InlineData(900, "15 minutes")]
    [InlineData(3600, "hour")]
    [InlineData(86_400, "24 hours")]
    [InlineData(90, "90 seconds")]
    [InlineData(5400, "90 minutes")]
    public void The_window_phrase_has_no_leading_one(int seconds, string expected)
    {
        Assert.Equal(expected, WatchTexts.WindowPhrase(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void The_subtitle_of_a_filter_with_bots_counted_names_them()
    {
        Assert.Equal(
            "Last hour · platform bot (not conversions) · bots included",
            WatchTexts.Subtitle(TimeSpan.FromHours(1), AnalyticsFilter.None with { Platform = "bot", IncludeBots = true }));
    }

    [Fact]
    public void The_words_of_the_panel_are_those_of_the_spec()
    {
        Assert.Equal("q quit · p pause · every 5 s", WatchTexts.Footer(TimeSpan.FromSeconds(5)));
        Assert.Equal("q quit · p pause · every 60 s", WatchTexts.Footer(TimeSpan.FromSeconds(60)));
        Assert.Equal("q quit · p resume · paused", WatchTexts.PausedFooter);
        Assert.Equal("Make the window larger to see the live panel: at least 61 columns and 13 rows.", WatchTexts.SmallWindow);
        Assert.Equal("Press q to quit.", WatchTexts.PressQ);
        Assert.Equal("Recent deliveries", WatchTexts.RecentDeliveries);
        Assert.Equal("of the newest 100", WatchTexts.NewestNote);
        Assert.Equal("none yet", WatchTexts.NoneYet);
        Assert.Equal("reading", WatchTexts.Reading);
    }

    private static TimeZoneInfo FixedZone(int hours) =>
        TimeZoneInfo.CreateCustomTimeZone("Test/Fixed", TimeSpan.FromHours(hours), "Test", "Test");
}
