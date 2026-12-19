using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// Decides whether the Secret Service store (<see cref="SecretToolStore"/>) can work: a D-Bus session
/// bus must be reachable and <c>secret-tool</c> must be on <c>PATH</c>. Kept apart from the store,
/// which only runs on Linux, so the detection can be tested on every platform.
/// </summary>
internal static class SecretToolLocator
{
    /// <summary>The program name looked up on <c>PATH</c>.</summary>
    public const string ProgramName = "secret-tool";

    /// <summary>The variable that holds the address of the D-Bus session bus.</summary>
    public const string SessionBusVariable = "DBUS_SESSION_BUS_ADDRESS";

    /// <summary>The variable that names the user's runtime directory, which holds the systemd user bus socket.</summary>
    public const string RuntimeDirectoryVariable = "XDG_RUNTIME_DIR";

    /// <summary>
    /// Finds <c>secret-tool</c> on <c>PATH</c> when a D-Bus session bus is reachable, which the Secret
    /// Service needs. A server without a desktop session usually has neither. Relative <c>PATH</c>
    /// entries are skipped.
    /// </summary>
    /// <param name="environment">The environment that holds <c>PATH</c> and the session bus address.</param>
    /// <returns>The full path of <c>secret-tool</c>, or <see langword="null"/> when the store cannot work.</returns>
    public static string? Find(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (!HasSessionBus(environment))
        {
            return null;
        }

        string? path = environment.Get("PATH");
        if (path is null)
        {
            return null;
        }

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathRooted(directory))
            {
                // A relative PATH entry would run whatever the current directory holds.
                continue;
            }

            string candidate = Path.Combine(directory, ProgramName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Whether a D-Bus session bus is reachable.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>
    /// <see langword="true"/> when <c>DBUS_SESSION_BUS_ADDRESS</c> is set or
    /// <c>$XDG_RUNTIME_DIR/bus</c> exists.
    /// </returns>
    public static bool HasSessionBus(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (environment.Get(SessionBusVariable) is not null)
        {
            return true;
        }

        // libdbus and GDBus fall back to the systemd user bus socket when the variable is unset.
        string? runtimeDirectory = environment.Get(RuntimeDirectoryVariable);
        return runtimeDirectory is not null && File.Exists(Path.Combine(runtimeDirectory, "bus"));
    }
}
