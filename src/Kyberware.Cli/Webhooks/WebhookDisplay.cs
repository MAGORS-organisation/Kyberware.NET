using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Kyberware.Cli.Output;

namespace Kyberware.Cli.Webhooks;

/// <summary>
/// How a webhook's URL is named in sentences and narrow columns: its host, or its address without
/// scheme, query and fragment (<c>hooks.example.com/kyberware</c>). Neither ever holds a query string,
/// so a token in one never reaches a status line or a log.
/// </summary>
/// <remarks>
/// The host is the ASCII (Punycode) form, so a look-alike Unicode host cannot pass for another one.
/// A URL that does not parse as an absolute URL with a host is shown as it is, with every invisible
/// character made visible (<see cref="TerminalText.Reveal(string)"/>), for both forms.
/// </remarks>
internal static class WebhookDisplay
{
    /// <summary>The host of a webhook URL, for example <c>hooks.example.com</c>.</summary>
    /// <param name="url">The webhook URL as the server sent it.</param>
    /// <returns>The host, or the revealed URL when it does not parse.</returns>
    public static string Host(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return TryParse(url, out _, out string? host) ? host : TerminalText.Reveal(url);
    }

    /// <summary>
    /// The address of a webhook URL without scheme, query and fragment: the host, then <c>:</c> and the
    /// port when it is not the scheme's default, then the path, where a lone <c>/</c> is left out. For
    /// example <c>hooks.example.com/kyberware</c>, <c>hooks.example.com:8443/kyberware</c> or
    /// <c>hooks.example.com</c>. An IPv6 host keeps its brackets (<c>[2001:db8::1]:8443/kyberware</c>),
    /// so its port stays apart.
    /// </summary>
    /// <param name="url">The webhook URL as the server sent it.</param>
    /// <returns>The address, or the revealed URL when it does not parse.</returns>
    public static string ShortUrl(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!TryParse(url, out Uri? uri, out string? host))
        {
            return TerminalText.Reveal(url);
        }

        string address = uri.HostNameType == UriHostNameType.IPv6 ? "[" + host + "]" : host;
        if (!uri.IsDefaultPort)
        {
            address += ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        }

        string path = uri.AbsolutePath;
        return path == "/" ? address : address + TerminalText.Reveal(path);
    }

    /// <summary>
    /// Parses a URL as an absolute URL with a host and reads its ASCII host. A path alone, which .NET
    /// reads as a file URL on Linux and macOS, has no host and does not count.
    /// </summary>
    /// <param name="url">The URL.</param>
    /// <param name="uri">The parsed URL.</param>
    /// <param name="host">The ASCII host, made visible.</param>
    /// <returns><see langword="true"/> when the URL parses and has a host.</returns>
    private static bool TryParse(string url, [NotNullWhen(true)] out Uri? uri, [NotNullWhen(true)] out string? host)
    {
        uri = null;
        host = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || parsed.IsFile || parsed.IsUnc)
        {
            return false;
        }

        string idn;
        try
        {
            idn = parsed.IdnHost;
        }
        catch (UriFormatException)
        {
            // A Unicode host without an ASCII form.
            return false;
        }

        if (idn.Length == 0)
        {
            return false;
        }

        uri = parsed;
        host = TerminalText.Reveal(idn);
        return true;
    }
}
