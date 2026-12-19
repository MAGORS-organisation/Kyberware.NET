using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// Which opener <see cref="SystemBrowserLauncher"/> chooses on each platform, how it starts it, and how it reads the
/// opener's outcome. Nothing is started, except by one Unix test: the opener runs through a recording fake.
/// </summary>
public sealed class SystemBrowserLauncherTests
{
    private const string Address = "http://127.0.0.1:8400/authorize?state=abc&code_challenge=xyz";

    private static readonly Uri SignIn = new(Address);

    public static TheoryData<string, string[], string?> UnixChoices => new()
    {
        { "OSX", [], "/usr/bin/open" },
        { "OSX", ["BROWSER=firefox"], "firefox" },
        { "LINUX", ["DISPLAY=:0"], "xdg-open" },
        { "LINUX", ["WAYLAND_DISPLAY=wayland-0"], "xdg-open" },
        { "LINUX", [], null },
        { "LINUX", ["BROWSER=wslview:xdg-open"], "wslview" },
        { "LINUX", ["BROWSER=:"], null },
        { "LINUX", ["BROWSER=:", "DISPLAY=:0"], "xdg-open" },
        { "LINUX", ["BROWSER= : firefox"], "firefox" },
        { "LINUX", ["DISPLAY=:0", "SSH_TTY=/dev/pts/1"], null },
        { "LINUX", ["SSH_CLIENT=203.0.113.7 51234 22"], null },
        { "OSX", ["SSH_CONNECTION=203.0.113.7 51234 198.51.100.2 22"], null },
        { "FREEBSD", ["DISPLAY=:0"], "xdg-open" },
    };

    [Fact]
    public void Windows_hands_the_address_to_the_shell_handler()
    {
        SystemBrowserLauncher launcher = Launcher(OSPlatform.Windows, []);

        BrowserCommand? command = launcher.Choose(SignIn);

        Assert.NotNull(command);
        Assert.Equal(SignIn.AbsoluteUri, command.FileName);
        Assert.Empty(command.Arguments);
        Assert.True(command.UseShellExecute);
    }

    [Theory]
    [InlineData("SSH_CONNECTION=203.0.113.7 51234 198.51.100.2 22")]
    [InlineData("SSH_CLIENT=203.0.113.7 51234 22")]
    [InlineData("SSH_TTY=/dev/pts/1")]
    public void An_ssh_session_opens_no_browser_on_windows_either(string variable)
    {
        Assert.Null(Launcher(OSPlatform.Windows, [variable]).Choose(SignIn));
    }

    [Theory]
    [MemberData(nameof(UnixChoices))]
    public void Elsewhere_the_opener_runs_through_sh_with_the_address_as_its_argument(string platform, string[] variables, string? opener)
    {
        BrowserCommand? command = Launcher(OSPlatform.Create(platform), variables).Choose(SignIn);

        if (opener is null)
        {
            Assert.Null(command);
            return;
        }

        Assert.NotNull(command);
        Assert.Equal("/bin/sh", command.FileName);
        Assert.False(command.UseShellExecute);
        Assert.Equal(new[] { "-c", SystemBrowserLauncher.UnixScript, opener, SignIn.AbsoluteUri }, command.Arguments);
    }

    [Fact]
    public void The_script_runs_the_opener_with_the_address_and_closes_its_streams()
    {
        Assert.Equal("exec \"$0\" \"$1\" </dev/null >/dev/null 2>&1", SystemBrowserLauncher.UnixScript);
        Assert.Equal(TimeSpan.FromSeconds(3), SystemBrowserLauncher.OpenerWait);
    }

    [Fact]
    public void An_address_full_of_shell_characters_stays_one_argument_and_never_enters_the_script()
    {
        Uri hostile = new("http://127.0.0.1:8400/callback?state=a b'c\"d;e$(id)&f=`g`|h");
        SystemBrowserLauncher launcher = Launcher(OSPlatform.Linux, ["DISPLAY=:0"]);

        BrowserCommand? command = launcher.Choose(hostile);

        Assert.NotNull(command);
        Assert.Equal(4, command.Arguments.Count);
        Assert.Equal(hostile.AbsoluteUri, command.Arguments[3]);
        Assert.Equal(SystemBrowserLauncher.UnixScript, command.Arguments[1]);
        Assert.DoesNotContain("127.0.0.1", command.Arguments[1], StringComparison.Ordinal);
        Assert.DoesNotContain(' ', command.Arguments[3]);
        Assert.Equal("xdg-open", command.Arguments[2]);
    }

    [Theory]
    [InlineData("ftp://127.0.0.1/file")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    public void Only_web_addresses_are_opened(string address)
    {
        Assert.Null(Launcher(OSPlatform.Windows, []).Choose(new Uri(address)));
        Assert.Null(Launcher(OSPlatform.OSX, []).Choose(new Uri(address)));
    }

    [Fact]
    public void A_relative_address_is_not_opened()
    {
        Assert.Null(Launcher(OSPlatform.OSX, []).Choose(new Uri("/authorize?state=abc", UriKind.Relative)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(null, true)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(127, false)]
    [InlineData(1, false)]
    public void The_outcome_of_the_opener_decides_whether_the_browser_opened(int? exitCode, bool opened)
    {
        List<BrowserCommand> started = [];
        SystemBrowserLauncher launcher = new(Environment(OSPlatform.OSX, []), command =>
        {
            started.Add(command);
            return exitCode;
        });

        Assert.Equal(opened, launcher.TryOpen(SignIn));
        BrowserCommand command = Assert.Single(started);
        Assert.Equal("/usr/bin/open", command.Arguments[2]);
    }

    public static TheoryData<string> OpenerFailures =>
    [
        nameof(Win32Exception),
        nameof(InvalidOperationException),
        nameof(PlatformNotSupportedException),
        nameof(FileNotFoundException),
    ];

    [Theory]
    [MemberData(nameof(OpenerFailures))]
    public void An_opener_that_cannot_start_means_no_browser(string failure)
    {
        Exception error = failure switch
        {
            nameof(Win32Exception) => new Win32Exception(2, "The system cannot find the file specified."),
            nameof(InvalidOperationException) => new InvalidOperationException("No file name was specified."),
            nameof(PlatformNotSupportedException) => new PlatformNotSupportedException("Not on this platform."),
            _ => new FileNotFoundException("The opener does not exist."),
        };
        SystemBrowserLauncher launcher = new(Environment(OSPlatform.Windows, []), _ => throw error);

        Assert.False(launcher.TryOpen(SignIn));
    }

    [Fact]
    public void Without_an_opener_nothing_is_started()
    {
        int runs = 0;
        SystemBrowserLauncher launcher = new(Environment(OSPlatform.Linux, ["SSH_TTY=/dev/pts/1", "DISPLAY=:0"]), _ =>
        {
            runs++;
            return 0;
        });

        Assert.False(launcher.TryOpen(SignIn));
        Assert.False(launcher.TryOpen(new Uri("ftp://127.0.0.1/file")));
        Assert.Equal(0, runs);
    }

    [Fact]
    public void A_unix_opener_starts_in_a_session_of_its_own_and_the_shell_handler_as_it_is()
    {
        BrowserCommand unix = Assert.IsType<BrowserCommand>(Launcher(OSPlatform.Linux, ["BROWSER=firefox"]).Choose(SignIn));
        BrowserCommand windows = Assert.IsType<BrowserCommand>(Launcher(OSPlatform.Windows, []).Choose(SignIn));

        ProcessStartInfo opener = SystemBrowserLauncher.StartInfo(unix);
        ProcessStartInfo handler = SystemBrowserLauncher.StartInfo(windows);

        Assert.True(opener.StartDetached);
        Assert.False(opener.UseShellExecute);
        Assert.Equal("/bin/sh", opener.FileName);
        Assert.Equal(["-c", SystemBrowserLauncher.UnixScript, "firefox", Address], opener.ArgumentList);
        Assert.False(handler.StartDetached);
        Assert.True(handler.UseShellExecute);
        Assert.Equal(Address, handler.FileName);
    }

    [Fact]
    public void On_unix_the_opener_leads_its_own_process_group_so_ctrl_c_in_the_terminal_does_not_reach_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows hands the address to the shell's handler, which is no child of the CLI.");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The one test here that starts a process: an opener that records its process id and its process group.
        using ScratchDirectory scratch = new();
        string ids = Path.Combine(scratch.FullPath, "ids");
        string opener = Path.Combine(scratch.FullPath, "opener");
        File.WriteAllText(opener, "#!/bin/sh\nps -o pid= -o pgid= -p $$ > '" + ids + "' 2>/dev/null\n");
        File.SetUnixFileMode(opener, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        bool opened = new SystemBrowserLauncher(Environment(OSPlatform.Linux, ["BROWSER=" + opener])).TryOpen(SignIn);

        Assert.True(opened);
        string[] fields = File.Exists(ids) ? File.ReadAllText(ids).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
        Assert.SkipWhen(fields.Length != 2, "ps cannot report the process group here.");
        Assert.Equal(fields[0], fields[1]);
    }

    /// <summary>A launcher whose opener must never run, for the tests of <see cref="SystemBrowserLauncher.Choose"/>.</summary>
    private static SystemBrowserLauncher Launcher(OSPlatform platform, string[] variables) =>
        new(Environment(platform, variables), _ => throw new InvalidOperationException("No opener may run in this test."));

    /// <summary>An environment of a platform with the given <c>NAME=value</c> variables.</summary>
    private static CliEnvironment Environment(OSPlatform platform, string[] variables)
    {
        Dictionary<string, string?> all = new(StringComparer.Ordinal);
        foreach (string variable in variables)
        {
            int equals = variable.IndexOf('=', StringComparison.Ordinal);
            all[variable[..equals]] = variable[(equals + 1)..];
        }

        return new CliEnvironment(
            all,
            platform,
            isInputRedirected: false,
            isOutputRedirected: false,
            isErrorRedirected: false,
            homeDirectory: Path.GetTempPath());
    }
}
