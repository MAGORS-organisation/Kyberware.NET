using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// Rules for profile names and the credential store entries named after them. A name is also a file name and a
/// keyring account, so it is strict.
/// </summary>
internal static class ProfileNames
{
    /// <summary>The longest suffix of a credential store entry (<see cref="Entry"/>).</summary>
    public const int MaxSuffixLength = 32;

    /// <summary>The profile used when nothing else names one.</summary>
    public const string Default = "default";

    /// <summary>The longest allowed profile name.</summary>
    public const int MaxLength = 64;

    /// <summary>Explains the rule to the user.</summary>
    public const string Rule =
        "A profile name has 1 to 64 characters: lowercase letters, digits, '-' and '_', starting with a letter or digit.";

    /// <summary>Checks a name against <c>^[a-z0-9][a-z0-9_-]{0,63}$</c>.</summary>
    /// <param name="name">The candidate name.</param>
    /// <returns><see langword="true"/> when the name is valid.</returns>
    public static bool IsValid([NotNullWhen(true)] string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength || !IsLowerAlphanumeric(name[0]))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!IsLowerAlphanumeric(c) && c is not '-' and not '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Throws a usage error when the name is not valid.</summary>
    /// <param name="name">The candidate name.</param>
    /// <exception cref="CliException">The name is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    /// <remarks>
    /// The message does not repeat the name: a mistyped command line can put an API key where the
    /// profile name belongs, and the key must not be echoed.
    /// </remarks>
    public static void EnsureValid([NotNull] string? name)
    {
        if (!IsValid(name))
        {
            throw new CliException("The profile name is not valid. " + Rule, ExitCodes.Usage);
        }
    }

    /// <summary>
    /// The name of a credential store entry that belongs to a profile but is not its key, such as
    /// <c>default.oidc</c>: the profile name, a <c>.</c> and a suffix. A <c>.</c> never occurs in a profile name, so
    /// such an entry never collides with a profile's own entry.
    /// </summary>
    /// <param name="profile">A valid profile name.</param>
    /// <param name="suffix">The suffix: <c>^[a-z0-9][a-z0-9-]{0,31}$</c>, for example <c>oidc</c> or <c>oidc-1</c>.</param>
    /// <returns><c>&lt;profile&gt;.&lt;suffix&gt;</c>.</returns>
    /// <exception cref="CliException">The profile name is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    /// <exception cref="ArgumentException">The suffix is not valid.</exception>
    public static string Entry(string profile, string suffix)
    {
        EnsureValid(profile);
        if (!IsValidSuffix(suffix))
        {
            throw new ArgumentException(
                "An entry suffix has 1 to 32 characters: lowercase letters, digits and '-', starting with a letter or digit.",
                nameof(suffix));
        }

        return profile + "." + suffix;
    }

    /// <summary>Whether a text names a credential store entry: a profile name, or a profile name, a <c>.</c> and a suffix.</summary>
    /// <param name="entry">The candidate entry.</param>
    /// <returns><see langword="true"/> when the entry is valid.</returns>
    public static bool IsValidEntry([NotNullWhen(true)] string? entry)
    {
        if (entry is null)
        {
            return false;
        }

        int dot = entry.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? IsValid(entry) : IsValid(entry[..dot]) && IsValidSuffix(entry[(dot + 1)..]);
    }

    /// <summary>Throws a usage error when a text does not name a credential store entry (<see cref="IsValidEntry"/>).</summary>
    /// <param name="entry">The candidate entry.</param>
    /// <exception cref="CliException">The entry is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    /// <remarks>
    /// The message is that of <see cref="EnsureValid"/>: users only ever type the profile name, and the message
    /// does not repeat it.
    /// </remarks>
    public static void EnsureValidEntry([NotNull] string? entry)
    {
        if (!IsValidEntry(entry))
        {
            throw new CliException("The profile name is not valid. " + Rule, ExitCodes.Usage);
        }
    }

    /// <summary>Checks a suffix against <c>^[a-z0-9][a-z0-9-]{0,31}$</c>.</summary>
    /// <param name="suffix">The candidate suffix.</param>
    /// <returns><see langword="true"/> when the suffix is valid.</returns>
    private static bool IsValidSuffix([NotNullWhen(true)] string? suffix)
    {
        if (string.IsNullOrEmpty(suffix) || suffix.Length > MaxSuffixLength || !IsLowerAlphanumeric(suffix[0]))
        {
            return false;
        }

        foreach (char c in suffix)
        {
            if (!IsLowerAlphanumeric(c) && c != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLowerAlphanumeric(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
