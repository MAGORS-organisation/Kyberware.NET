using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Kyberware.Persistence.Fast.Configuration;

/// <summary>A setting that has a new name.</summary>
/// <param name="Old">The old key, for example <c>Kyberware:Edge:Interstitial:AutoRedirectMs</c>.</param>
/// <param name="New">The new key.</param>
/// <param name="Default">The default. An old name with this value changes nothing, so nobody has to act.</param>
/// <param name="StillWorks">
/// <see langword="true"/> for a name that <c>docs/api-stability.md</c> made stable: it works until the next major version.
/// <see langword="false"/> for a name from before <c>1.0.0-b1</c>: the service does not start.
/// </param>
/// <param name="Hint">The names of the setting in Docker Compose and in Helm, or <see langword="null"/>.</param>
public sealed record RenamedSetting(string Old, string New, string Default, bool StillWorks = false, string? Hint = null);

/// <summary>Finds the settings with an old name, which the configuration binder ignores without a message.</summary>
public static partial class RenamedSettings
{
    /// <summary>
    /// Gives the value of an old name that still works to the new name, and refuses each other old name that would lose its
    /// effect.
    /// </summary>
    /// <param name="configuration">The configuration of the service, before a module reads it.</param>
    /// <param name="settings">The settings that have a new name.</param>
    /// <returns>The old names that are in use, for <see cref="Log"/>.</returns>
    /// <exception cref="InvalidOperationException">The value of an old name would be ignored.</exception>
    /// <remarks>
    /// An old name does not matter when it has the default value, or the value of the new name. So the configuration files of
    /// an earlier release work without a change, and an operator can set both names to go back to that release at any time.
    /// The messages have no value, because a later setting can be a secret.
    /// </remarks>
    public static IReadOnlyList<RenamedSetting> Apply(IConfiguration configuration, params IReadOnlyList<RenamedSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(settings);

        List<RenamedSetting> used = [];
        List<string> problems = [];

        foreach (RenamedSetting setting in settings)
        {
            string? old = configuration[setting.Old];
            string? current = configuration[setting.New];

            if (!HasEffect(old, setting.Default))
            {
                continue;
            }

            if (setting.StillWorks)
            {
                used.Add(setting);
            }

            if (IsSame(current, old))
            {
                continue;
            }

            if (!setting.StillWorks)
            {
                problems.Add($"{setting.Old} has a new name since 1.0.0-b1: {setting.New}. Give the new name the value of the old one. {setting.Hint}".TrimEnd());
            }
            else if (HasEffect(current, setting.Default))
            {
                problems.Add($"{setting.Old} and {setting.New} are the same setting, but their values are different. Remove {setting.Old}.");
            }
            else
            {
                configuration[setting.New] = old;
            }
        }

        return problems.Count == 0 ? used : throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
    }

    /// <summary>Writes a warning for each old name that is in use.</summary>
    /// <param name="logger">The logger of the service.</param>
    /// <param name="used">The result of <see cref="Apply"/>.</param>
    public static void Log(ILogger logger, IReadOnlyList<RenamedSetting> used)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(used);

        foreach (RenamedSetting setting in used)
        {
            LogOldName(logger, setting.Old, setting.New);
        }
    }

    private static bool HasEffect(string? value, string standard) => !string.IsNullOrWhiteSpace(value) && !IsSame(value, standard);

    private static bool IsSame(string? value, string? other) => string.Equals(value?.Trim(), other?.Trim(), StringComparison.OrdinalIgnoreCase);

    [LoggerMessage(
        EventId = 5906,
        Level = LogLevel.Warning,
        Message = "The setting {Old} is deprecated. Use {New}. The old name works until the next major version.")]
    private static partial void LogOldName(ILogger logger, string old, string @new);
}
