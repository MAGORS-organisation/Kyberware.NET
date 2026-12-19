using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Cli.Watch;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Watch;

public sealed class PanelSinkTests
{
    private const string Esc = "\u001b";

    private static readonly DateTimeOffset Now = new(2026, 12, 5, 21, 14, 5, TimeSpan.Zero);

    [Fact]
    public void Start_takes_the_screen_and_then_registers_the_signals_once()
    {
        List<string> log = [];
        using RecordingWriter writer = new(log.Add);
        ManualTerminalSignals signals = new(log.Add);
        PanelSink sink = Sink(writer, signals, out _);

        sink.Start();

        Assert.Equal(["write", "register"], log.ToArray());
        Assert.Equal(1, signals.Registrations);
        Assert.StartsWith(Esc + "[?1049h", writer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Stop_ends_the_registration_before_it_gives_the_screen_back()
    {
        List<string> log = [];
        using RecordingWriter writer = new(log.Add);
        ManualTerminalSignals signals = new(log.Add);
        PanelSink sink = Sink(writer, signals, out _);
        sink.Start();
        sink.Refresh(Live(), WatchTestData.Settings(), Now);

        sink.Stop();

        Assert.Equal(["write", "register", "write", "dispose", "write"], log.ToArray());
        Assert.Equal(1, signals.Disposed);
        Assert.False(signals.IsRegistered);
        Assert.EndsWith(Esc + "[?25h" + Esc + "[?1049l", writer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_suspend_holds_the_frames_and_the_resume_draws_one_full_frame_although_nothing_changed()
    {
        using RecordingWriter writer = new();
        ManualTerminalSignals signals = new();
        PanelSink sink = Sink(writer, signals, out _);
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        sink.Start();
        sink.Refresh(state, settings, Now);
        int frames = writer.Writes.Count;

        signals.Suspend();
        state.ApplyEvent(WatchTestData.Snapshot(clicks: 200), Now + TimeSpan.FromSeconds(5));
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(5));

        Assert.Equal(frames + 1, writer.Writes.Count);
        Assert.Equal(Esc + "[?25h" + Esc + "[?1049l", writer.Writes[^1]);

        signals.Resume();
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(6));

        Assert.Equal(frames + 3, writer.Writes.Count);
        Assert.Equal(Esc + "[?1049h" + Esc + "[?25l" + Esc + "[2J", writer.Writes[^2]);
        Assert.StartsWith(Esc + "[2J" + Esc + "[1;1H", writer.Writes[^1], StringComparison.Ordinal);
        Assert.Contains("200", writer.Writes[^1], StringComparison.Ordinal);

        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(7));
        Assert.Equal(frames + 3, writer.Writes.Count);
    }

    [Fact]
    public void A_frame_is_drawn_only_when_the_state_changed()
    {
        using RecordingWriter writer = new();
        PanelSink sink = Sink(writer, new ManualTerminalSignals(), out _);
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        sink.Start();

        sink.Refresh(state, settings, Now);
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(1));
        state.ApplyEvent(WatchTestData.Heartbeat(), Now + TimeSpan.FromSeconds(2));
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(2));

        Assert.Equal(3, writer.Writes.Count);
        Assert.StartsWith(Esc + "[2J", writer.Writes[1], StringComparison.Ordinal);
        Assert.StartsWith(Esc + "[1;1H", writer.Writes[2], StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_frame_heals_the_screen_every_30_seconds()
    {
        using RecordingWriter writer = new();
        PanelSink sink = Sink(writer, new ManualTerminalSignals(), out _);
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        sink.Start();
        sink.Refresh(state, settings, Now);

        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(29));
        Assert.Equal(2, writer.Writes.Count);

        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(30));
        Assert.Equal(3, writer.Writes.Count);
        Assert.StartsWith(Esc + "[2J", writer.Writes[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_resize_draws_a_full_frame()
    {
        using RecordingWriter writer = new();
        PanelSink sink = Sink(writer, new ManualTerminalSignals(), out IAnsiConsole console);
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        sink.Start();
        sink.Refresh(state, settings, Now);

        console.Profile.Width = 100;
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(1));

        Assert.Equal(3, writer.Writes.Count);
        Assert.StartsWith(Esc + "[2J", writer.Writes[^1], StringComparison.Ordinal);
        ScreenBuffer screen = ScreenBuffer.Play(writer.Text);
        Assert.Equal(99, WatchPanel.Cells(screen.Lines[0]));
    }

    [Fact]
    public void A_paused_panel_is_drawn_again_only_on_a_resize_a_resume_or_a_repaint()
    {
        using RecordingWriter writer = new();
        ManualTerminalSignals signals = new();
        PanelSink sink = Sink(writer, signals, out IAnsiConsole console);
        WatchState state = Live();
        WatchSettings settings = WatchTestData.Settings();
        sink.Start();
        sink.Refresh(state, settings, Now);
        state.TogglePause(WatchViewBuilder.Build(state, settings, Now, TimeZoneInfo.Utc));
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(1));
        int paused = writer.Writes.Count;

        state.ApplyEvent(WatchTestData.Snapshot(clicks: 300), Now + TimeSpan.FromSeconds(2));
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(2));
        Assert.Equal(paused, writer.Writes.Count);

        console.Profile.Width = 90;
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(3));
        Assert.Equal(paused + 1, writer.Writes.Count);
        Assert.DoesNotContain("300", writer.Writes[^1], StringComparison.Ordinal);
        Assert.Contains("paused 21:14:05", writer.Writes[^1], StringComparison.Ordinal);

        signals.Suspend();
        signals.Resume();
        sink.Refresh(state, settings, Now + TimeSpan.FromSeconds(4));
        Assert.Equal(paused + 4, writer.Writes.Count);
        Assert.DoesNotContain("300", writer.Writes[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_terminal_that_cannot_be_written_at_the_start_is_e9()
    {
        using RecordingWriter writer = new() { Failure = () => new IOException("Broken pipe.") };
        ManualTerminalSignals signals = new();
        PanelSink sink = Sink(writer, signals, out _);

        CliException error = Assert.Throws<CliException>(sink.Start);
        sink.Stop();

        Assert.Equal("Cannot write to the terminal: Broken pipe.", error.Message);
        Assert.Equal("Run the command again in a terminal.", error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.IsType<IOException>(error.InnerException);
        Assert.Equal(0, signals.Registrations);
        Assert.Equal(0, signals.Disposed);
    }

    [Fact]
    public void A_frame_that_cannot_be_written_is_e9()
    {
        using RecordingWriter writer = new();
        PanelSink sink = Sink(writer, new ManualTerminalSignals(), out _);
        sink.Start();
        writer.Failure = () => new IOException("The handle is invalid.");

        CliException error = Assert.Throws<CliException>(() => sink.Refresh(Live(), WatchTestData.Settings(), Now));

        Assert.Equal("Cannot write to the terminal: The handle is invalid.", error.Message);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    [Fact]
    public void The_feed_methods_do_nothing_in_the_panel()
    {
        using RecordingWriter writer = new();
        PanelSink sink = Sink(writer, new ManualTerminalSignals(), out _);
        sink.Start();
        int writes = writer.Writes.Count;

        sink.Report(new WatchNotice(true, "The live stream broke off. Trying again at 21:14:06.", null));

        Assert.Equal(writes, writer.Writes.Count);
    }

    [Fact]
    public void The_posix_signals_register_and_dispose_without_error_on_every_system()
    {
        using IDisposable registration = new PosixTerminalSignals().Register(() => { }, () => { });

        registration.Dispose();
    }

    [Fact]
    public async Task A_sigcont_calls_the_resume_action()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "SIGCONT exists on Unix only.");

        TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (new PosixTerminalSignals().Register(() => { }, () => resumed.TrySetResult()))
        {
            ProcessStartInfo start = new("kill") { UseShellExecute = false };
            start.ArgumentList.Add("-CONT");
            start.ArgumentList.Add(System.Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            using Process? kill = Process.Start(start);
            Assert.NotNull(kill);
            await kill.WaitForExitAsync(TestContext.Current.CancellationToken);

            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    private static PanelSink Sink(RecordingWriter writer, ManualTerminalSignals signals, out IAnsiConsole console)
    {
        // The console only tells the size; nothing is written through it.
        console = ConsoleFactory.Create(writer, colors: false);
        console.Profile.Width = 80;
        console.Profile.Height = 24;
        Dictionary<string, string?> variables = new(StringComparer.Ordinal) { ["TERM"] = "xterm-256color" };
        CliEnvironment environment = new(variables, OSPlatform.Linux, false, false, false, Path.GetTempPath());
        PanelScreen screen = PanelScreen.Create(writer, colors: false, environment);
        return new PanelSink(screen, console, TimeZoneInfo.Utc, new FixedTimeProvider { Now = Now }, signals, ChartGlyphs.Full);
    }

    private static WatchState Live()
    {
        WatchState state = new();
        state.ApplyEvent(WatchTestData.Snapshot(), Now);
        return state;
    }
}
