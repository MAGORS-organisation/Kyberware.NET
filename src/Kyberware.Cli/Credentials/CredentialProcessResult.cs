using System.Globalization;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// What a keyring helper program returned. <see cref="StandardOutput"/> may hold a credential, so
/// <see cref="ToString"/> shows the exit code only and nothing here is ever logged as a whole.
/// </summary>
internal sealed class CredentialProcessResult
{
    private const int MaxSummaryLength = 200;

    /// <summary>Creates the result.</summary>
    /// <param name="exitCode">The exit code.</param>
    /// <param name="standardOutput">Everything the program wrote to standard output.</param>
    /// <param name="standardError">Everything the program wrote to standard error.</param>
    public CredentialProcessResult(int exitCode, string standardOutput, string standardError)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput ?? string.Empty;
        StandardError = standardError ?? string.Empty;
    }

    /// <summary>The exit code.</summary>
    public int ExitCode { get; }

    /// <summary>Standard output. May hold a credential: never log or show it.</summary>
    public string StandardOutput { get; }

    /// <summary>Standard error.</summary>
    public string StandardError { get; }

    /// <summary>
    /// The first non-empty line of standard error, without the credential and shortened, for an
    /// error message; the exit code when standard error is empty.
    /// </summary>
    /// <param name="secret">The credential involved in the call, or <see langword="null"/>.</param>
    /// <returns>A short diagnostic.</returns>
    public string ErrorSummary(string? secret)
    {
        string[] lines = StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return ToString();
        }

        string line = CredentialSecrets.Redact(lines[0], secret);
        return line.Length <= MaxSummaryLength ? line : string.Concat(line.AsSpan(0, MaxSummaryLength), "...");
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"exit code {ExitCode}");
}
