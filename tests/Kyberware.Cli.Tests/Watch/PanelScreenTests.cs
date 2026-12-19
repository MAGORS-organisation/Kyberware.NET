using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Watch;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Watch;

public sealed partial class PanelScreenTests
{
    private const string Esc = "\u001b";

    /// <summary>The entry with the alternate screen: alternate screen, cursor hidden, screen erased.</summary>
    private const string EnterAlternate = Esc + "[?1049h" + Esc + "[?25l" + Esc + "[2J";

    /// <summary>The exit with the alternate screen and colors off: cursor shown, alternate screen left.</summary>
    private const string LeaveAlternate = Esc + "[?25h" + Esc + "[?1049l";

    /// <summary>A frame of two lines on a screen with more rows, colors off.</summary>
    private const string TwoLines =
        Esc + "[1;1Hab" + Esc + "[0K" + Esc + "[2;1Hcd" + Esc + "[0K" + Esc + "[3;1H" + Esc + "[0J";

    private static readonly PanelLine[] Lines =
    [
        new([new PanelSegment("ab", PanelTone.Plain)]),
        new([new PanelSegment("c", PanelTone.Plain), new PanelSegment("d", PanelTone.Dim)]),
    ];

    private static readonly PanelSize Size = new(80, 24);

    [Fact]
    public void Enter_takes_the_alternate_screen_hides_the_cursor_and_erases_it_in_one_write()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = PanelScreen.Create(writer, colors: false, Environment("Linux", "xterm-256color"));

        screen.Enter();

        Assert.Equal([EnterAlternate], writer.Writes.ToArray());
        Assert.Equal(1, writer.Flushes);
    }

    [Fact]
    public void A_frame_is_one_write_with_absolute_positions_and_erases()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Draw(Lines, Size, full: false);

        Assert.Equal([EnterAlternate, TwoLines], writer.Writes.ToArray());
        Assert.Equal(2, writer.Flushes);
    }

    [Fact]
    public void A_full_frame_erases_the_screen_first()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Draw(Lines, Size, full: true);

        Assert.Equal(Esc + "[2J" + TwoLines, writer.Writes[^1]);
    }

    [Fact]
    public void A_frame_as_tall_as_the_screen_erases_nothing_below()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Draw(Lines, new PanelSize(80, 2), full: false);

        Assert.Equal(Esc + "[1;1Hab" + Esc + "[0K" + Esc + "[2;1Hcd" + Esc + "[0K", writer.Writes[^1]);
    }

    [Fact]
    public void Leave_shows_the_cursor_and_leaves_the_alternate_screen()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        screen.Draw(Lines, Size, full: false);

        screen.Leave();
        screen.Leave();

        Assert.Equal([EnterAlternate, TwoLines, LeaveAlternate], writer.Writes.ToArray());
    }

    [Fact]
    public void Without_the_alternate_screen_the_prompt_continues_under_the_last_frame()
    {
        using RecordingWriter writer = new();
        AnsiCapabilities capabilities = AnsiCapabilities.Create(
            writer,
            new AnsiWriterSettings { Ansi = AnsiSupport.Yes, ColorSystem = ColorSystemSupport.NoColors });
        capabilities.AlternateBuffer = false;
        PanelScreen screen = PanelScreen.Create(writer, capabilities, colors: false);

        screen.Enter();
        screen.Draw(Lines, Size, full: false);
        screen.Leave();

        Assert.Equal(
            [Esc + "[?25l" + Esc + "[2J", TwoLines, Esc + "[?25h" + Esc + "[3;1H"],
            writer.Writes.ToArray());
    }

    [Fact]
    public void Nothing_is_drawn_before_the_screen_is_entered()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = PanelScreen.Create(writer, colors: false, Environment("Linux", "xterm"));

        screen.Draw(Lines, Size, full: true);
        screen.Leave();

        Assert.Empty(writer.Writes);
    }

    [Fact]
    public void No_line_feed_is_ever_written()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Draw(Lines, Size, full: true);
        screen.Draw(Lines, Size, full: false);
        screen.Leave();

        Assert.DoesNotContain('\n', writer.Text);
        Assert.DoesNotContain('\r', writer.Text);
    }

    [Fact]
    public void Colors_off_write_no_style_sequence_at_all()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Draw([new PanelLine(AllTones())], Size, full: true);
        screen.Leave();

        Assert.False(screen.Colors);
        Assert.DoesNotMatch(StyleSequence(), writer.Text);
        Assert.Contains(Esc + "[1;1H", writer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Colors_on_draw_each_tone_in_its_style()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = PanelScreen.Create(writer, colors: true, Environment("Linux", "xterm-256color"));
        screen.Enter();

        screen.Draw([new PanelLine(AllTones())], Size, full: false);
        screen.Leave();

        Assert.True(screen.Colors);
        Assert.Equal(
            Esc + "[1;1H"
                + "p"
                + Esc + "[1mT" + Esc + "[0m"
                + Esc + "[2md" + Esc + "[0m"
                + Esc + "[32m✓" + Esc + "[0m"
                + Esc + "[93m!" + Esc + "[0m"
                + Esc + "[91m✗" + Esc + "[0m"
                + Esc + "[36mc" + Esc + "[0m"
                + Esc + "[35mi" + Esc + "[0m"
                + Esc + "[0m" + Esc + "[0K"
                + Esc + "[2;1H" + Esc + "[0J",
            writer.Writes[1]);
        Assert.Equal(Esc + "[0m" + LeaveAlternate, writer.Writes[2]);
    }

    [Theory]
    [InlineData("Linux", "foot", true, false)]
    [InlineData("Linux", "xterm-256color", true, false)]
    [InlineData("OSX", "xterm-256color", true, false)]
    [InlineData("Linux", null, false, true)]
    [InlineData("Linux", "", false, true)]
    [InlineData("OSX", null, false, true)]
    [InlineData("Linux", "dumb", false, false)]
    [InlineData("Linux", "DUMB", false, false)]
    [InlineData("Windows", "dumb", false, false)]
    [InlineData("Windows", "Dumb", false, false)]
    [InlineData("Windows", null, true, false)]
    [InlineData("Windows", "xterm", true, false)]
    public void The_panel_is_drawn_by_the_platform_of_the_environment_and_term(
        string platform,
        string? term,
        bool canDraw,
        bool termMissing)
    {
        using RecordingWriter writer = new();

        PanelScreen screen = PanelScreen.Create(writer, colors: false, Environment(platform, term));

        Assert.Equal(canDraw, screen.CanDraw);
        Assert.Equal(termMissing, screen.TermMissing);
    }

    [Fact]
    public void Suspend_gives_the_screen_back_once_and_nothing_is_drawn_until_resume()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        screen.Draw(Lines, Size, full: false);

        screen.Suspend();
        screen.Suspend();
        screen.Draw(Lines, Size, full: true);

        Assert.Equal([EnterAlternate, TwoLines, LeaveAlternate], writer.Writes.ToArray());
        Assert.False(screen.NeedsFullFrame);
    }

    [Fact]
    public void Resume_takes_the_screen_again_and_asks_for_a_full_frame_which_clears_the_request()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        screen.Suspend();

        screen.Resume();

        Assert.Equal(EnterAlternate, writer.Writes[^1]);
        Assert.True(screen.NeedsFullFrame);

        screen.Draw(Lines, Size, full: false);
        Assert.True(screen.NeedsFullFrame);

        screen.Draw(Lines, Size, full: true);
        Assert.False(screen.NeedsFullFrame);
        Assert.Equal(Esc + "[2J" + TwoLines, writer.Writes[^1]);
    }

    [Fact]
    public void Resume_without_suspend_writes_nothing_but_asks_for_a_full_frame()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);

        screen.Resume();

        Assert.Equal([EnterAlternate], writer.Writes.ToArray());
        Assert.True(screen.NeedsFullFrame);
    }

    [Fact]
    public void Leave_after_suspend_writes_nothing()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        screen.Suspend();

        screen.Leave();
        screen.Resume();

        Assert.Equal([EnterAlternate, LeaveAlternate], writer.Writes.ToArray());
    }

    [Fact]
    public async Task A_suspend_from_another_thread_never_splits_a_frame()
    {
        using RecordingWriter writer = new();
        using ManualResetEventSlim release = new();
        PanelScreen screen = Entered(writer);
        writer.Release = release;

        Task draw = Task.Run(() => screen.Draw(Lines, Size, full: false), TestContext.Current.CancellationToken);
        Assert.True(writer.Holding.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Task suspend = Task.Run(screen.Suspend, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.False(suspend.IsCompleted);
        release.Set();
        await draw;
        await suspend;

        Assert.Equal([EnterAlternate, TwoLines, LeaveAlternate], writer.Writes.ToArray());
    }

    [Fact]
    public void Leave_swallows_a_failure_of_the_terminal()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        writer.Failure = () => new IOException("Broken pipe");

        screen.Leave();
        screen.Leave();

        Assert.Equal([EnterAlternate], writer.Writes.ToArray());
    }

    [Fact]
    public void A_frame_that_cannot_be_written_throws()
    {
        using RecordingWriter writer = new();
        PanelScreen screen = Entered(writer);
        writer.Failure = () => new IOException("Broken pipe");

        IOException error = Assert.Throws<IOException>(() => screen.Draw(Lines, Size, full: false));

        Assert.Equal("Broken pipe", error.Message);
    }

    private static PanelScreen Entered(RecordingWriter writer)
    {
        PanelScreen screen = PanelScreen.Create(writer, colors: false, Environment("Linux", "xterm-256color"));
        screen.Enter();
        return screen;
    }

    private static PanelSegment[] AllTones() =>
    [
        new("p", PanelTone.Plain),
        new("T", PanelTone.Bold),
        new("d", PanelTone.Dim),
        new("✓", PanelTone.Ok),
        new("!", PanelTone.Attention),
        new("✗", PanelTone.Failed),
        new("c", PanelTone.Clicks),
        new("i", PanelTone.Installs),
    ];

    private static CliEnvironment Environment(string platform, string? term)
    {
        Dictionary<string, string?> variables = new(StringComparer.Ordinal);
        if (term is not null)
        {
            variables["TERM"] = term;
        }

        OSPlatform os = platform switch
        {
            "Windows" => OSPlatform.Windows,
            "OSX" => OSPlatform.OSX,
            _ => OSPlatform.Linux,
        };
        return new CliEnvironment(variables, os, false, false, false, Path.GetTempPath());
    }

    [GeneratedRegex(@"\u001b\[[0-9;]*m", RegexOptions.CultureInvariant)]
    private static partial Regex StyleSequence();
}
