namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The answer of the authorization endpoint, as the browser brings it to the loopback redirect address:
/// <c>?code&amp;state[&amp;iss]</c> or <c>?error&amp;error_description&amp;state[&amp;iss]</c>.
/// </summary>
/// <param name="State">The state, which must be the one this sign-in sent.</param>
/// <param name="Code">The authorization code, or <see langword="null"/>; a secret until it is exchanged.</param>
/// <param name="Error">The error code, or <see langword="null"/>.</param>
/// <param name="ErrorDescription">The error description, or <see langword="null"/>.</param>
/// <param name="Issuer">The <c>iss</c> parameter (RFC 9207), or <see langword="null"/>.</param>
/// <remarks><see cref="ToString"/> never shows the code.</remarks>
internal sealed record AuthorizationAnswer(string State, string? Code, string? Error, string? ErrorDescription, string? Issuer)
{
    /// <summary>Describes the answer without its code.</summary>
    /// <returns>Whether it carries a code, its error and its issuer.</returns>
    public override string ToString() =>
        "AuthorizationAnswer { HasCode = " + (Code is null ? "false" : "true")
        + ", Error = " + (Error ?? "none")
        + ", Issuer = " + (Issuer ?? "none") + " }";

    /// <summary>
    /// Reads the answer from an address the browser ended on: only when its scheme, host, port and path are those
    /// of the redirect address and it carries a <c>state</c>.
    /// </summary>
    /// <param name="address">The address, absolute.</param>
    /// <param name="redirectUri">The loopback redirect address of this sign-in.</param>
    /// <returns>The answer, or <see langword="null"/>.</returns>
    public static AuthorizationAnswer? Parse(Uri address, Uri redirectUri)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(redirectUri);

        if (!IsRedirectAddress(address, redirectUri))
        {
            return null;
        }

        Dictionary<string, string> parameters = ReadQuery(address.Query);
        if (!parameters.TryGetValue("state", out string? state) || state.Length == 0)
        {
            return null;
        }

        return new AuthorizationAnswer(
            state,
            Value(parameters, "code"),
            Value(parameters, "error"),
            Value(parameters, "error_description"),
            Value(parameters, "iss"));
    }

    /// <summary>Whether an address has the scheme, host, port and path of the redirect address.</summary>
    /// <param name="address">The address.</param>
    /// <param name="redirectUri">The loopback redirect address.</param>
    /// <returns><see langword="true"/> when they match.</returns>
    public static bool IsRedirectAddress(Uri address, Uri redirectUri)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(redirectUri);

        return address.IsAbsoluteUri
            && string.Equals(address.Scheme, redirectUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(address.Host, redirectUri.Host, StringComparison.OrdinalIgnoreCase)
            && address.Port == redirectUri.Port
            && string.Equals(address.AbsolutePath, redirectUri.AbsolutePath, StringComparison.Ordinal);
    }

    /// <summary>
    /// The parameters of a query, unescaped as a form (<c>+</c> is a space); the first of a repeated name counts.
    /// </summary>
    /// <param name="query">The query, with or without its <c>?</c>.</param>
    /// <returns>The parameters by name.</returns>
    private static Dictionary<string, string> ReadQuery(string query)
    {
        Dictionary<string, string> parameters = new(StringComparer.Ordinal);
        string text = query.StartsWith('?') ? query[1..] : query;
        foreach (string pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string name = Unescape(equals < 0 ? pair : pair[..equals]);
            string value = equals < 0 ? string.Empty : Unescape(pair[(equals + 1)..]);
            _ = parameters.TryAdd(name, value);
        }

        return parameters;
    }

    /// <summary>A parameter, or <see langword="null"/> when it is absent or empty.</summary>
    /// <param name="parameters">The parameters.</param>
    /// <param name="name">The name.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    private static string? Value(Dictionary<string, string> parameters, string name) =>
        parameters.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;

    /// <summary>Unescapes one name or value of a query.</summary>
    /// <param name="text">The escaped text.</param>
    /// <returns>The text.</returns>
    private static string Unescape(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
}
