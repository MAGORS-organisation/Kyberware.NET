using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Opens an address in the user's browser with the operating system's opener: the shell's handler for the address
/// on Windows, <c>BROWSER</c>, <c>/usr/bin/open</c> on macOS or <c>xdg-open</c> under a graphical session elsewhere.
/// </summary>
/// <remarks>
/// <para>
/// The address only ever reaches the opener as a process argument: on Unix through <see cref="UnixScript"/>, which
/// runs the opener as <c>$0</c> with the address as <c>$1</c>, so no shell interprets the address, and the
/// opener's standard streams go to <c>/dev/null</c>, so nothing reaches the terminal. The opener leads a session of
/// its own, so Ctrl+C in the terminal ends the CLI but never a browser the opener started (<see cref="StartInfo"/>).
/// </para>
/// <para>
/// No browser is opened in an SSH session: it would open on the remote computer's screen or in an invisible
/// session, and a browser on the user's own computer could not reach the remote computer's 127.0.0.1 anyway.
/// </para>
/// </remarks>
internal sealed class SystemBrowserLauncher : IBrowserLauncher
{
    /// <summary>The script <c>/bin/sh -c</c> runs: the opener (<c>$0</c>) with the address (<c>$1</c>), streams closed.</summary>
    public const string UnixScript = "exec \"$0\" \"$1\" </dev/null >/dev/null 2>&1";

    /// <summary>How long an opener may run before it counts as started; one that ends earlier reports its exit code.</summary>
    public static readonly TimeSpan OpenerWait = TimeSpan.FromSeconds(3);

    /// <summary>The variables whose presence means an SSH session.</summary>
    private static readonly string[] s_sshVariables = ["SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY"];

    /// <summary>The environment: platform and variables.</summary>
    private readonly CliEnvironment _environment;

    /// <summary>Runs an opener: its exit code, or <see langword="null"/> when it still runs after <see cref="OpenerWait"/>.</summary>
    private readonly Func<BrowserCommand, int?> _run;

    /// <summary>Creates the launcher of an environment.</summary>
    /// <param name="environment">The environment: platform and variables.</param>
    public SystemBrowserLauncher(CliEnvironment environment)
        : this(environment, RunOpener)
    {
    }

    /// <summary>Creates the launcher with another way to run the opener, for tests.</summary>
    /// <param name="environment">The environment: platform and variables.</param>
    /// <param name="run">
    /// Runs an opener and returns its exit code, or <see langword="null"/> when it still runs after
    /// <see cref="OpenerWait"/>.
    /// </param>
    internal SystemBrowserLauncher(CliEnvironment environment, Func<BrowserCommand, int?> run)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(run);
        _environment = environment;
        _run = run;
    }

    /// <inheritdoc/>
    public bool TryOpen(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);

        BrowserCommand? command = Choose(address);
        if (command is null)
        {
            return false;
        }

        int? exitCode;
        try
        {
            exitCode = _run(command);
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException
            or PlatformNotSupportedException
            or FileNotFoundException)
        {
            return false;
        }

        // An opener that still runs has started a browser or handed the address to one; one that ended with an
        // error code (xdg-open 3 or 4: no browser or no handler; sh 127: no such opener) has not.
        return exitCode is null or 0;
    }

    /// <summary>
    /// The process that opens an address, decided from the platform and the variables of the environment alone.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>
    /// The command, or <see langword="null"/> when no browser should or can be opened: the address is not absolute
    /// <c>http</c> or <c>https</c>, the session is an SSH session, or no opener is known (no <c>BROWSER</c>, not
    /// macOS, and neither <c>DISPLAY</c> nor <c>WAYLAND_DISPLAY</c>).
    /// </returns>
    internal BrowserCommand? Choose(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https"))
        {
            return null;
        }

        if (s_sshVariables.Any(IsSet))
        {
            return null;
        }

        if (_environment.Platform == OSPlatform.Windows)
        {
            return new BrowserCommand(address.AbsoluteUri, [], UseShellExecute: true);
        }

        string? opener = BrowserVariable();
        if (opener is null && _environment.Platform == OSPlatform.OSX)
        {
            opener = "/usr/bin/open";
        }
        else if (opener is null && (IsSet("DISPLAY") || IsSet("WAYLAND_DISPLAY")))
        {
            opener = "xdg-open";
        }

        return opener is null
            ? null
            : new BrowserCommand("/bin/sh", ["-c", UnixScript, opener, address.AbsoluteUri], UseShellExecute: false);
    }

    /// <summary>Whether a variable is set to something other than blanks.</summary>
    /// <param name="name">The variable.</param>
    /// <returns><see langword="true"/> when it is set.</returns>
    private bool IsSet(string name) => !string.IsNullOrWhiteSpace(_environment.Get(name));

    /// <summary>
    /// The opener <c>BROWSER</c> names: its first entry that is not blank, the entries separated by <c>:</c>. The
    /// entry is one program name: it is neither split nor searched for <c>%s</c>.
    /// </summary>
    /// <returns>The program, or <see langword="null"/> when <c>BROWSER</c> names none.</returns>
    private string? BrowserVariable()
    {
        string? value = _environment.Get("BROWSER");
        if (value is null)
        {
            return null;
        }

        foreach (string entry in value.Split(':'))
        {
            string program = entry.Trim();
            if (program.Length > 0)
            {
                return program;
            }
        }

        return null;
    }

    /// <summary>
    /// How an opener is started: a shell-executed address as it is; any other opener as the leader of a session of its
    /// own (<see cref="ProcessStartInfo.StartDetached"/>, <c>setsid</c> before the opener runs).
    /// </summary>
    /// <param name="command">The command.</param>
    /// <returns>The start information.</returns>
    /// <remarks>
    /// A plain child stays in the CLI's process group, the terminal's foreground group: Ctrl+C while the sign-in waits
    /// would then also end a browser the opener runs in the foreground (<c>BROWSER=firefox</c>, or xdg-open without a
    /// known desktop) with every tab opened in it meanwhile. The detached opener keeps its process id, so its exit code
    /// still tells whether it failed.
    /// </remarks>
    internal static ProcessStartInfo StartInfo(BrowserCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new ProcessStartInfo(command.FileName, command.Arguments)
        {
            UseShellExecute = command.UseShellExecute,
            StartDetached = !command.UseShellExecute,
        };
    }

    /// <summary>
    /// Starts an opener (<see cref="StartInfo"/>). A shell-executed address counts as opened once started; any other
    /// opener is given <see cref="OpenerWait"/> to fail.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <returns>
    /// 0 for a shell-executed address; the exit code of an opener that ended within <see cref="OpenerWait"/>;
    /// <see langword="null"/> for one that still runs, which is neither killed nor awaited further.
    /// </returns>
    private static int? RunOpener(BrowserCommand command)
    {
        using Process? process = Process.Start(StartInfo(command));
        if (command.UseShellExecute)
        {
            return 0;
        }

        if (process is null)
        {
            return -1;
        }

        return process.WaitForExit(OpenerWait) ? process.ExitCode : null;
    }
}
