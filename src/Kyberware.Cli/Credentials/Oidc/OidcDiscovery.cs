using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The identity provider's discovery document (OIDC Discovery 1.0, RFC 8414), checked: its issuer is the
/// authority the server published, and the endpoints the sign-in uses are valid addresses.
/// </summary>
/// <param name="Issuer">The issuer, equal to the authority (one trailing <c>/</c> aside).</param>
/// <param name="AuthorizationEndpoint">The authorization endpoint; set for a browser or paste sign-in.</param>
/// <param name="TokenEndpoint">The token endpoint.</param>
/// <param name="DeviceAuthorizationEndpoint">The device authorization endpoint (RFC 8628), or <see langword="null"/>.</param>
/// <param name="RevocationEndpoint">The revocation endpoint (RFC 7009), or <see langword="null"/>.</param>
/// <param name="ScopesSupported">The <c>scopes_supported</c>, or <see langword="null"/> when the document lists none.</param>
/// <param name="CodeChallengeMethods">The <c>code_challenge_methods_supported</c>, or <see langword="null"/>.</param>
/// <param name="IssParameterSupported">Whether the authorization answer always carries <c>iss</c> (RFC 9207).</param>
internal sealed record OidcDiscovery(
    string Issuer,
    Uri? AuthorizationEndpoint,
    Uri TokenEndpoint,
    Uri? DeviceAuthorizationEndpoint,
    Uri? RevocationEndpoint,
    IReadOnlyList<string>? ScopesSupported,
    IReadOnlyList<string>? CodeChallengeMethods,
    bool IssParameterSupported)
{
    /// <summary>The hint for an issuer that is not the authority.</summary>
    private const string IssuerHint = "Ask the server operator to set Kyberware:Identity:Oidc:Authority to the identity provider's issuer.";

    /// <summary>Reads and checks the discovery document of the server's identity provider.</summary>
    /// <param name="http">The sender of identity provider requests.</param>
    /// <param name="server">The server's single sign-on settings.</param>
    /// <param name="method">How the sign-in runs, which decides the endpoints it needs.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The document.</returns>
    /// <exception cref="CliException">
    /// The document cannot be read (exit code <see cref="ExitCodes.ServerError"/>), or it names another issuer, lacks
    /// an endpoint the sign-in needs, names an endpoint that is not a valid address, or does not support what the
    /// sign-in needs (exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static async Task<OidcDiscovery> LoadAsync(
        OidcHttp http,
        ServerSignIn server,
        SignInMethod method,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(server);

        string authority = server.Authority.OriginalString;
        string trimmed = WithoutTrailingSlash(authority);
        JsonElement document = await http.GetJsonAsync(new Uri(trimmed + OidcConstants.DiscoverySuffix, UriKind.Absolute), cancellationToken);
        string shownAuthority = OidcText.Shown(authority);

        string? issuer = OidcJson.String(document, "issuer");
        if (issuer is null || !string.Equals(WithoutTrailingSlash(issuer), trimmed, StringComparison.Ordinal))
        {
            throw new CliException(
                "The identity provider at " + shownAuthority + " names another issuer: " + (issuer is null ? "none" : OidcText.Shown(issuer)) + ".",
                ExitCodes.InvalidData,
                IssuerHint);
        }

        bool browser = method is SignInMethod.Browser or SignInMethod.Paste;
        string? tokenText = Present(OidcJson.String(document, "token_endpoint"));
        string? authorizationText = Present(OidcJson.String(document, "authorization_endpoint"));
        if (tokenText is null)
        {
            throw MissingEndpoint(shownAuthority, "token");
        }

        if (browser && authorizationText is null)
        {
            throw MissingEndpoint(shownAuthority, "authorization");
        }

        Uri? authorization = browser ? Used(authorizationText!, server.Authority, shownAuthority) : null;
        Uri token = Used(tokenText, server.Authority, shownAuthority);

        string? deviceText = Present(OidcJson.String(document, "device_authorization_endpoint"));
        Uri? device = method == SignInMethod.Device && deviceText is not null
            ? Used(deviceText, server.Authority, shownAuthority)
            : Unused(deviceText, server.Authority);
        Uri? revocation = Unused(Present(OidcJson.String(document, "revocation_endpoint")), server.Authority);

        IReadOnlyList<string>? challengeMethods = OidcJson.Strings(document, "code_challenge_methods_supported");
        if (browser && challengeMethods is not null && !challengeMethods.Contains(Pkce.Method, StringComparer.Ordinal))
        {
            throw new CliException(
                "The identity provider does not support PKCE with S256, which the CLI needs to sign in safely.",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to allow PKCE (S256) for client " + OidcText.Shown(server.ClientId) + ".");
        }

        if (method == SignInMethod.Device && device is null)
        {
            throw new CliException(
                "The identity provider does not offer sign-in with a code on another device.",
                ExitCodes.InvalidData,
                "Sign in in a browser with `kyberware login --sso`, or with `kyberware login --no-browser` on a computer without one.");
        }

        return new OidcDiscovery(
            issuer,
            authorization,
            token,
            device,
            revocation,
            OidcJson.Strings(document, "scopes_supported"),
            challengeMethods,
            OidcJson.IsTrue(document, "authorization_response_iss_parameter_supported"));
    }

    /// <summary>
    /// Whether an address may be used as an endpoint of the identity provider: absolute, with a host, without user
    /// information or fragment, and <c>https</c> or the scheme of the authority itself.
    /// </summary>
    /// <param name="text">The address as the identity provider names it.</param>
    /// <param name="authority">The authority.</param>
    /// <param name="endpoint">The address.</param>
    /// <returns><see langword="true"/> for a valid endpoint.</returns>
    public static bool IsValidEndpoint(string text, Uri authority, [NotNullWhen(true)] out Uri? endpoint)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(authority);

        endpoint = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed)
            || parsed.Scheme is not ("http" or "https")
            || (parsed.Scheme != Uri.UriSchemeHttps
                && (parsed.Scheme != authority.Scheme
                    || (!parsed.IsLoopback && !string.Equals(parsed.Host, authority.Host, StringComparison.OrdinalIgnoreCase))))
            || string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || text.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        endpoint = parsed;
        return true;
    }

    /// <summary>The failure for an endpoint that is not a valid address.</summary>
    /// <param name="shownAuthority">The authority as messages show it.</param>
    /// <param name="endpoint">The endpoint as the identity provider named it, or <see langword="null"/> for none.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.InvalidData"/>).</returns>
    public static CliException InvalidEndpoint(string shownAuthority, string? endpoint) =>
        new(
            "The identity provider at " + shownAuthority + " names an endpoint that is not a valid https address: "
                + (endpoint is null ? "none" : OidcText.Shown(endpoint)) + ".",
            ExitCodes.InvalidData,
            OidcText.AuthorityHint);

    /// <summary>A text with one trailing <c>/</c> removed.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text without its last character when that is a <c>/</c>.</returns>
    public static string WithoutTrailingSlash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.EndsWith('/') ? text[..^1] : text;
    }

    /// <summary>The failure for an endpoint the document does not name.</summary>
    /// <param name="shownAuthority">The authority as messages show it.</param>
    /// <param name="kind"><c>token</c> or <c>authorization</c>.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.InvalidData"/>).</returns>
    private static CliException MissingEndpoint(string shownAuthority, string kind) =>
        new(
            "The identity provider at " + shownAuthority + " does not name its " + kind + " endpoint.",
            ExitCodes.InvalidData,
            OidcText.AuthorityHint);

    /// <summary>An endpoint the sign-in uses: it must be valid.</summary>
    /// <param name="text">The endpoint as named.</param>
    /// <param name="authority">The authority.</param>
    /// <param name="shownAuthority">The authority as messages show it.</param>
    /// <returns>The endpoint.</returns>
    /// <exception cref="CliException">The endpoint is not valid (exit code <see cref="ExitCodes.InvalidData"/>).</exception>
    private static Uri Used(string text, Uri authority, string shownAuthority) =>
        IsValidEndpoint(text, authority, out Uri? endpoint) ? endpoint : throw InvalidEndpoint(shownAuthority, text);

    /// <summary>An endpoint the sign-in does not use: an invalid one counts as absent.</summary>
    /// <param name="text">The endpoint as named, or <see langword="null"/>.</param>
    /// <param name="authority">The authority.</param>
    /// <returns>The endpoint, or <see langword="null"/>.</returns>
    private static Uri? Unused(string? text, Uri authority) =>
        text is not null && IsValidEndpoint(text, authority, out Uri? endpoint) ? endpoint : null;

    /// <summary>A text, or <see langword="null"/> when it is empty or white space.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    private static string? Present(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
