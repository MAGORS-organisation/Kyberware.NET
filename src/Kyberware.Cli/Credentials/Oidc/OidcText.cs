using Kyberware.Cli.Output;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// How texts that the identity provider or the server chose (an error, a description, an issuer, a client id) appear
/// in a message, and the texts of the sign-in that several types share.
/// </summary>
internal static class OidcText
{
    /// <summary>The hint that sends the user through <c>kyberware login</c> once more.</summary>
    public const string RunLoginAgainHint = "Run `kyberware login` again.";

    /// <summary>The hint that sends the user through <c>kyberware login --device</c> once more.</summary>
    public const string RunDeviceLoginAgainHint = "Run `kyberware login --device` again.";

    /// <summary>The hint for an answer that does not belong to this sign-in.</summary>
    public const string RepeatsHint = "Run `kyberware login` again; if this repeats, tell the server operator.";

    /// <summary>The hint for a server address that is not used for a sign-in.</summary>
    public const string AuthorityHint =
        "Ask the server operator to check the identity provider's address (Kyberware:Identity:Oidc:Authority).";

    /// <summary>The message for an answer of the identity provider that refused the sign-in (<c>access_denied</c>).</summary>
    public const string AccessDenied = "The sign-in was refused or cancelled at the identity provider.";

    /// <summary>The hint of <see cref="AccessDenied"/>.</summary>
    public const string AccessDeniedHint =
        "Run `kyberware login` again, or ask the identity provider's administrator whether your account may use the Kyberware CLI.";

    /// <summary>The error code of a refused sign-in.</summary>
    public const string AccessDeniedError = "access_denied";

    /// <summary>What ends a text that was cut.</summary>
    private const string Ellipsis = "…";

    /// <summary>
    /// A text of the identity provider or the server as a message shows it: its first line only, with its control
    /// characters replaced (<see cref="TerminalText.Sanitize(string)"/>), at most
    /// <see cref="OidcConstants.MaxShownText"/> characters (a longer one is cut to 199 and ends with <c>…</c>).
    /// </summary>
    /// <param name="value">The text.</param>
    /// <returns>The text to show.</returns>
    public static string Shown(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        string line = TerminalText.Sanitize(TerminalText.SplitLines(value)[0]);
        if (line.Length <= OidcConstants.MaxShownText)
        {
            return line;
        }

        int cut = OidcConstants.MaxShownText - 1;
        if (char.IsHighSurrogate(line[cut - 1]))
        {
            cut--;
        }

        return string.Concat(line.AsSpan(0, cut), Ellipsis);
    }

    /// <summary>A text with its first letter in lower case, for a note that follows <c>Profile &lt;name&gt;: </c>.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The text, its first character lower case.</returns>
    public static string LowerFirst(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return value;
        }

        ReadOnlySpan<char> first = [char.ToLowerInvariant(value[0])];
        return string.Concat(first, value.AsSpan(1));
    }
}
