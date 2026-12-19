using Kyberware.Cli.Credentials;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Domains;

/// <summary>Checks the domain values a user types before any request is sent.</summary>
internal static class DomainInputs
{
    /// <summary>
    /// Reads a host the way the server stores it: <see cref="HostNormalizer"/> drops a scheme, a
    /// port, a path, a trailing dot and a leading <c>www.</c>, lower-cases it and turns an
    /// internationalized name into punycode.
    /// </summary>
    /// <param name="text">The host as typed, for example <c>Go.Example.com.</c>.</param>
    /// <returns>The normalized host, for example <c>go.example.com</c>.</returns>
    /// <exception cref="CliException">
    /// The text is not a host (<c>"&lt;text&gt;" is not a domain name. Use a host such as go.example.com.</c>,
    /// exit code <see cref="ExitCodes.Usage"/>); a key pasted by mistake is not repeated.
    /// </exception>
    public static string ParseHost(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.Trim();
        if (HostNormalizer.TryNormalize(trimmed, out string host))
        {
            return host;
        }

        throw new CliException(
            "\"" + ApiKeyShape.RedactKeys(trimmed) + "\" is not a domain name. Use a host such as go.example.com.",
            ExitCodes.Usage);
    }
}
