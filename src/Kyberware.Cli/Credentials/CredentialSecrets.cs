namespace Kyberware.Cli.Credentials;

/// <summary>Checks a credential before a store accepts it. No message ever repeats the credential.</summary>
internal static class CredentialSecrets
{
    /// <summary>
    /// The longest credential any store accepts, in characters. 2048 ASCII characters fit the 2560-byte blob of the
    /// Windows Credential Manager, one <c>security -i</c> command line of the macOS Keychain (4095 characters, with
    /// the longest entry name and no character that needs escaping) and the standard input <c>secret-tool</c> reads.
    /// Longer tokens are split over several entries by their owner.
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>Throws a usage error when the credential is empty, too long or has control characters.</summary>
    /// <param name="secret">The credential.</param>
    /// <exception cref="CliException">The credential is not acceptable (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static void EnsureValid(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new CliException("The credential is empty.", ExitCodes.Usage);
        }

        if (secret.Length > MaxLength)
        {
            throw new CliException("The credential is too long to store.", ExitCodes.Usage);
        }

        foreach (char c in secret)
        {
            if (char.IsControl(c))
            {
                throw new CliException(
                    "The credential contains control characters such as a line break, so it cannot be stored.",
                    ExitCodes.Usage);
            }
        }
    }

    /// <summary>Whether every character is printable ASCII (space to tilde).</summary>
    /// <param name="secret">The credential.</param>
    /// <returns><see langword="true"/> when the credential is printable ASCII only.</returns>
    public static bool IsPrintableAscii(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        foreach (char c in secret)
        {
            if (c is < ' ' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Replaces every occurrence of the credential in a text, for diagnostics from helper programs.</summary>
    /// <param name="text">The text, for example a helper program's error output.</param>
    /// <param name="secret">The credential, or <see langword="null"/> when none was involved.</param>
    /// <returns>The text without the credential.</returns>
    public static string Redact(string text, string? secret)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "[redacted]", StringComparison.Ordinal);
    }
}
