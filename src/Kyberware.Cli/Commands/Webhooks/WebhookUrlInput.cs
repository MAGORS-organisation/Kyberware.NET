using Kyberware.Domain.Abuse;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// Reads the <c>&lt;url&gt;</c> of <c>webhooks add</c> before the profile is read. Only the shape is checked
/// here: an absolute <c>http</c> or <c>https</c> address of at most 2048 characters without white space,
/// control characters or user information. Whether it must be HTTPS and resolve to a public address stays with
/// the server, which may allow private destinations.
/// </summary>
internal static class WebhookUrlInput
{
    /// <summary>The example address of the messages.</summary>
    private const string Example = "https://hooks.example.com/kyberware";

    /// <summary>Checks the address and returns it trimmed.</summary>
    /// <param name="text">The argument as typed, or <see langword="null"/>.</param>
    /// <returns>The trimmed address as an absolute URI; its <see cref="Uri.OriginalString"/> is the text to send.</returns>
    /// <exception cref="CliException">The address fails a check (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static Uri Parse(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new CliException("Name the address that receives the events, for example " + Example + ".", ExitCodes.Usage);
        }

        if (trimmed.Length > TargetUrlPolicy.MaxUrlLength)
        {
            throw new CliException(
                "The address is longer than the 2048 characters the server accepts.",
                ExitCodes.Usage,
                "Use a shorter address.");
        }

        if (trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            throw new CliException(
                "\"" + WebhookText.Echo(trimmed) + "\" is not a web address: it holds a space or a control character.",
                ExitCodes.Usage,
                "Use an address such as " + Example + ".");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new CliException(
                "\"" + WebhookText.Echo(trimmed) + "\" is not a web address.",
                ExitCodes.Usage,
                "Use an HTTPS address such as " + Example + ".");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new CliException(
                "The address holds a user name or password, which every key that may read webhooks would see.",
                ExitCodes.Usage,
                "Leave them out, and let the endpoint check the Kyberware-Signature header instead.");
        }

        return uri;
    }
}
