using System.Globalization;

using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Infrastructure;

using Spectre.Console;

namespace Kyberware.Cli.Tests.Output;

public sealed class DownloadProgressTests : IDisposable
{
    private const string Esc = "\u001b";

    private readonly StringWriter _stderr = new(CultureInfo.InvariantCulture);

    private readonly FixedTimeProvider _clock = new();

    public static TheoryData<bool> Colors => [false, true];

    [Theory]
    [MemberData(nameof(Colors))]
    public void Frames_rewrite_the_line_with_a_carriage_return_and_pad_over_the_frame_before(bool colors)
    {
        using (DownloadProgress progress = new(CreateConsole(colors, 80), show: true, _clock))
        {
            progress.Report(532);
            _clock.Now += TimeSpan.FromMilliseconds(300);
            progress.Report(1400);
        }

        string expected =
            "\rDownloading 532 bytes"
            + "\rDownloading 1.4 kB   "
            + "\r" + new string(' ', "Downloading 1.4 kB".Length) + "\r";
        Assert.Equal(expected, _stderr.ToString());
        Assert.DoesNotContain(Esc, _stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void At_most_one_frame_is_written_per_250_milliseconds()
    {
        using DownloadProgress progress = new(CreateConsole(colors: false, 80), show: true, _clock);

        progress.Report(1_000);
        _clock.Now += TimeSpan.FromMilliseconds(249);
        progress.Report(2_000);
        _clock.Now += TimeSpan.FromMilliseconds(1);
        progress.Report(3_000);
        progress.Report(4_000);

        Assert.Equal("\rDownloading 1.0 kB\rDownloading 3.0 kB", _stderr.ToString());
    }

    [Fact]
    public void A_frame_longer_than_the_width_is_cut_one_character_short_of_it()
    {
        using DownloadProgress progress = new(CreateConsole(colors: false, 12), show: true, _clock);

        progress.Report(532);

        Assert.Equal("\rDownloading", _stderr.ToString());
    }

    [Theory]
    [MemberData(nameof(Colors))]
    public void Show_replaces_the_line_at_once_and_later_reports_are_ignored(bool colors)
    {
        using (DownloadProgress progress = new(CreateConsole(colors, 80), show: true, _clock))
        {
            progress.Report(1_000);
            progress.Show("Checking the archive");
            _clock.Now += TimeSpan.FromSeconds(5);
            progress.Report(2_000);
        }

        string expected =
            "\rDownloading 1.0 kB"
            + "\rChecking the archive"
            + "\r" + new string(' ', "Checking the archive".Length) + "\r";
        Assert.Equal(expected, _stderr.ToString());
    }

    [Fact]
    public void Show_writes_its_text_sanitized()
    {
        using DownloadProgress progress = new(CreateConsole(colors: false, 80), show: true, _clock);

        progress.Show("Checking" + Esc + "[31m");

        Assert.Equal("\rChecking\uFFFD[31m", _stderr.ToString());
    }

    [Fact]
    public void Nothing_is_written_when_the_progress_is_not_shown()
    {
        using (DownloadProgress progress = new(CreateConsole(colors: false, 80), show: false, _clock))
        {
            progress.Report(532);
            progress.Show("Checking the archive");
        }

        Assert.Equal(string.Empty, _stderr.ToString());
    }

    [Fact]
    public void Dispose_without_a_frame_writes_nothing_and_a_second_dispose_changes_nothing()
    {
        DownloadProgress progress = new(CreateConsole(colors: false, 80), show: true, _clock);

        progress.Dispose();
        progress.Dispose();
        progress.Report(532);

        Assert.Equal(string.Empty, _stderr.ToString());
    }

    public void Dispose() => _stderr.Dispose();

    private IAnsiConsole CreateConsole(bool colors, int width)
    {
        IAnsiConsole console = ConsoleFactory.Create(_stderr, colors);
        console.Profile.Width = width;
        return console;
    }
}
