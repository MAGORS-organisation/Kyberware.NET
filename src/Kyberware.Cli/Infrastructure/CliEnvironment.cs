using System.Collections;
using System.Runtime.InteropServices;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Every fact the CLI reads from its process in one injectable place: environment variables, the
/// operating system, whether the standard streams are terminals, the home and configuration
/// directories and the clock. Tests build one with fixed values instead of touching the real process.
/// </summary>
internal sealed class CliEnvironment
{
    /// <summary>Overrides the configuration directory.</summary>
    public const string ConfigDirectoryVariable = "KYBERWARE_CONFIG_DIR";

    /// <summary>Selects the profile when <c>--profile</c> is not given.</summary>
    public const string ProfileVariable = "KYBERWARE_PROFILE";

    /// <summary>Selects the server when <c>--server</c> is not given.</summary>
    public const string ServerVariable = "KYBERWARE_SERVER";

    /// <summary>An API key used as it is for this process and never stored.</summary>
    public const string ApiKeyVariable = "KYBERWARE_API_KEY";

    /// <summary>Turns colors off when set to any non-empty value (see no-color.org).</summary>
    public const string NoColorVariable = "NO_COLOR";

    private readonly IReadOnlyDictionary<string, string?> _variables;

    /// <summary>Creates an environment from explicit values.</summary>
    /// <param name="variables">The environment variables.</param>
    /// <param name="platform">The operating system the CLI runs on.</param>
    /// <param name="isInputRedirected">Whether standard input is not a terminal.</param>
    /// <param name="isOutputRedirected">Whether standard output is not a terminal.</param>
    /// <param name="isErrorRedirected">Whether standard error is not a terminal.</param>
    /// <param name="homeDirectory">The user's home directory.</param>
    /// <param name="clock">The clock; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    public CliEnvironment(
        IReadOnlyDictionary<string, string?> variables,
        OSPlatform platform,
        bool isInputRedirected,
        bool isOutputRedirected,
        bool isErrorRedirected,
        string homeDirectory,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(homeDirectory);

        _variables = variables;
        Platform = platform;
        IsInputRedirected = isInputRedirected;
        IsOutputRedirected = isOutputRedirected;
        IsErrorRedirected = isErrorRedirected;
        HomeDirectory = homeDirectory;
        Clock = clock ?? TimeProvider.System;
        ConfigDirectory = ResolveConfigDirectory();
    }

    /// <summary>The operating system the CLI runs on.</summary>
    public OSPlatform Platform { get; }

    /// <summary>Whether standard input is not a terminal (a pipe or a file).</summary>
    public bool IsInputRedirected { get; }

    /// <summary>Whether standard output is not a terminal (a pipe or a file).</summary>
    public bool IsOutputRedirected { get; }

    /// <summary>Whether standard error is not a terminal (a pipe or a file).</summary>
    public bool IsErrorRedirected { get; }

    /// <summary>Whether standard input and standard output are both a terminal, so the CLI may prompt.</summary>
    public bool IsInteractive => !IsInputRedirected && !IsOutputRedirected;

    /// <summary>The user's home directory.</summary>
    public string HomeDirectory { get; }

    /// <summary>The clock.</summary>
    public TimeProvider Clock { get; }

    /// <summary>
    /// The directory that holds <c>config.json</c> and the credentials file store:
    /// <c>KYBERWARE_CONFIG_DIR</c> when set, otherwise <c>%APPDATA%\Kyberware</c> on Windows,
    /// <c>~/Library/Application Support/Kyberware</c> on macOS and <c>$XDG_CONFIG_HOME/kyberware</c>
    /// or <c>~/.config/kyberware</c> elsewhere.
    /// </summary>
    public string ConfigDirectory { get; }

    /// <summary>Creates the environment of the running process.</summary>
    /// <returns>The real environment.</returns>
    public static CliEnvironment FromProcess()
    {
        Dictionary<string, string?> variables = new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name)
            {
                variables[name] = entry.Value as string;
            }
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            home = variables.GetValueOrDefault("HOME") ?? Directory.GetCurrentDirectory();
        }

        return new CliEnvironment(
            variables,
            DetectPlatform(),
            Console.IsInputRedirected,
            Console.IsOutputRedirected,
            Console.IsErrorRedirected,
            home);
    }

    /// <summary>Reads an environment variable.</summary>
    /// <param name="name">The variable name.</param>
    /// <returns>The value, or <see langword="null"/> when the variable is not set or is empty.</returns>
    public string? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _variables.TryGetValue(name, out string? value) && !string.IsNullOrEmpty(value) ? value : null;
    }

    private static OSPlatform DetectPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return OSPlatform.Windows;
        }

        if (OperatingSystem.IsMacOS())
        {
            return OSPlatform.OSX;
        }

        if (OperatingSystem.IsLinux())
        {
            return OSPlatform.Linux;
        }

        return OperatingSystem.IsFreeBSD() ? OSPlatform.FreeBSD : OSPlatform.Create("UNKNOWN");
    }

    private string ResolveConfigDirectory()
    {
        string? explicitDirectory = Get(ConfigDirectoryVariable);
        if (explicitDirectory is not null)
        {
            return Path.GetFullPath(explicitDirectory);
        }

        if (Platform == OSPlatform.Windows)
        {
            string appData = Get("APPDATA") ?? Path.Combine(HomeDirectory, "AppData", "Roaming");
            return Path.Combine(appData, "Kyberware");
        }

        if (Platform == OSPlatform.OSX)
        {
            return Path.Combine(HomeDirectory, "Library", "Application Support", "Kyberware");
        }

        // The XDG Base Directory specification ignores a relative XDG_CONFIG_HOME.
        string? xdgConfigHome = Get("XDG_CONFIG_HOME");
        string configHome = xdgConfigHome is not null && Path.IsPathRooted(xdgConfigHome)
            ? xdgConfigHome
            : Path.Combine(HomeDirectory, ".config");
        return Path.Combine(configHome, "kyberware");
    }
}
