using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Reads the address of a Kyberware server as the user typed it and brings it into one form: an
/// absolute <c>http</c> or <c>https</c> URL without a trailing slash, query, fragment or user
/// information. An address without a scheme gets <c>https://</c>.
/// </summary>
internal static class ServerAddress
{
    /// <summary>The hint shown with an address that cannot be used.</summary>
    private const string Hint = "Give the address of the Kyberware server, for example https://go.example.com.";

    /// <summary>Reads and normalises a server address.</summary>
    /// <param name="value">The address, for example <c>go.example.com</c> or <c>https://go.example.com/</c>.</param>
    /// <returns>The normalised address.</returns>
    /// <exception cref="CliException">The address is not usable (exit code <see cref="ExitCodes.Usage"/>).</exception>
    /// <remarks>Messages do not repeat the address: a mistyped command line can put a key where it belongs.</remarks>
    public static Uri Parse(string? value)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new CliException("The server address is empty.", ExitCodes.Usage, Hint);
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("http" or "https")
            || string.IsNullOrEmpty(uri.Host))
        {
            throw new CliException("The server address is not a valid http or https URL.", ExitCodes.Usage, Hint);
        }

        // System.Uri takes a key for a host name; used as one it would be printed in messages and
        // sent to a DNS resolver.
        if (ApiKeyShape.LooksLikeKey(uri.Host)
            || uri.Segments.Any(segment => ApiKeyShape.LooksLikeKey(segment.Trim('/'))))
        {
            throw new CliException(
                "The server address looks like an API key, so it is not used.",
                ExitCodes.Usage,
                "Give the key with `kyberware login --with-token` or KYBERWARE_API_KEY, and the server with --server <url>.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new CliException(
                "The server address must not contain a user name or password.",
                ExitCodes.Usage,
                "Sign in with an API key instead: `kyberware login`.");
        }

        return new Uri(Format(uri), UriKind.Absolute);
    }

    /// <summary>The address as stored in the configuration and shown to the user.</summary>
    /// <param name="server">The server address.</param>
    /// <returns>Scheme, host, port and base path, without a trailing slash.</returns>
    public static string Format(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server
            .GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
            .TrimEnd('/');
    }

    /// <summary>Whether two addresses name the same server once normalised.</summary>
    /// <param name="stored">An address from the configuration.</param>
    /// <param name="server">A normalised address.</param>
    /// <returns><see langword="true"/> when both normalise to the same text, ignoring case.</returns>
    public static bool Same(string? stored, Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return false;
        }

        try
        {
            return string.Equals(Format(Parse(stored)), Format(server), StringComparison.OrdinalIgnoreCase);
        }
        catch (CliException)
        {
            return false;
        }
    }

    /// <summary>Whether requests to the server travel unencrypted over the network.</summary>
    /// <param name="server">The server address.</param>
    /// <returns><see langword="true"/> for <c>http</c> to a host other than the loopback interface.</returns>
    public static bool IsUnencrypted(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Scheme == Uri.UriSchemeHttp && !server.IsLoopback;
    }
}
