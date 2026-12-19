using System.Diagnostics.CodeAnalysis;

using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The single sign-on settings the Kyberware server publishes (<c>GET /api/v1/auth/config</c>), checked: the identity
/// provider's address (the authority), the client id of the CLI, the audience the server expects in a token, and
/// the scopes to ask for.
/// </summary>
/// <param name="Authority">The identity provider's address as the server published it, trimmed.</param>
/// <param name="ClientId">The client id of the CLI at the identity provider.</param>
/// <param name="Audience">
/// The audience the server expects; never <see langword="null"/>, empty only for a renewal of a profile whose
/// settings were edited by hand.
/// </param>
/// <param name="Scopes">The scopes the server publishes, trimmed and distinct, or <c>openid</c> alone.</param>
internal sealed record ServerSignIn(Uri Authority, string ClientId, string Audience, IReadOnlyList<string> Scopes)
{
    /// <summary>The hint for a server whose single sign-on settings cannot be used: sign in with an API key.</summary>
    private const string ApiKeyHint = "Sign in with an API key instead: run `kyberware login` and paste the key.";

    /// <summary>Checks the published settings, in the order of the oidc spec §1.3.</summary>
    /// <param name="config">The settings as the server published them.</param>
    /// <param name="serverAddress">The server address, for the messages.</param>
    /// <param name="warnings">Where a warning about an unencrypted identity provider goes: the steps writer.</param>
    /// <returns>The checked settings.</returns>
    /// <exception cref="CliException">
    /// The server does not offer single sign-on or its settings cannot work (exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static ServerSignIn From(AuthConfigResponse config, string serverAddress, IOutputWriter warnings)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(serverAddress);
        ArgumentNullException.ThrowIfNull(warnings);

        if (!config.OidcEnabled)
        {
            throw new CliException(
                "The server at " + serverAddress + " does not offer single sign-on.",
                ExitCodes.InvalidData,
                ApiKeyHint);
        }

        string? authorityText = Trimmed(config.Authority);
        if (authorityText is null || !TryParseAuthority(authorityText, out Uri? authority))
        {
            throw new CliException(
                "The server's single sign-on settings name no valid identity provider address.",
                ExitCodes.InvalidData,
                "Ask the server operator to check Kyberware:Identity:Oidc:Authority (KYBERWARE_OIDC_AUTHORITY).");
        }

        string clientId = Trimmed(config.ClientId)
            ?? throw new CliException(
                "The server offers single sign-on but names no client id for the CLI.",
                ExitCodes.InvalidData,
                "Ask the server operator to set Kyberware:Identity:Oidc:ClientId (KYBERWARE_OIDC_CLIENT_ID) to the identity"
                    + " provider's public client for the Kyberware CLI.");

        IReadOnlyList<string> scopes = ScopesOf(config.Scopes);

        string audience = Trimmed(config.Audience)
            ?? throw new CliException(
                "The server names no token audience, so it refuses every single sign-on token.",
                ExitCodes.InvalidData,
                "Ask the server operator to set Kyberware:Identity:Oidc:Audience (KYBERWARE_OIDC_AUDIENCE). Until then, sign in"
                    + " with an API key: run `kyberware login` and paste the key.");

        if (authority.Scheme == Uri.UriSchemeHttp)
        {
            warnings.Warning(
                "The identity provider's address uses http, so sign-in tokens cross the network unencrypted. Use https outside a"
                + " local test setup.");
        }

        return new ServerSignIn(authority, clientId, audience, scopes);
    }

    /// <summary>
    /// The published scopes, trimmed, the empty ones dropped and each once (ordinal), in their order; <c>openid</c>
    /// alone when none is left.
    /// </summary>
    /// <param name="published">The scopes as published.</param>
    /// <returns>The scopes.</returns>
    /// <exception cref="CliException">
    /// A scope has a character outside RFC 6749's NQCHAR (exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static IReadOnlyList<string> ScopesOf(IEnumerable<string?>? published)
    {
        List<string> scopes = [];
        foreach (string? candidate in published ?? [])
        {
            string? scope = Trimmed(candidate);
            if (scope is null || scopes.Contains(scope, StringComparer.Ordinal))
            {
                continue;
            }

            if (!IsScopeToken(scope))
            {
                throw new CliException(
                    "The server's single sign-on scopes include one that is not valid: " + OidcText.Shown(scope) + ".",
                    ExitCodes.InvalidData,
                    "Ask the server operator to check Kyberware:Identity:Oidc:Scopes.");
            }

            scopes.Add(scope);
        }

        return scopes.Count == 0 ? [OidcConstants.OpenIdScope] : scopes;
    }

    /// <summary>
    /// Whether a text is one scope token: only the characters RFC 6749 allows (NQCHAR: <c>%x21 / %x23-5B / %x5D-7E</c>).
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <returns><see langword="true"/> for a valid scope.</returns>
    public static bool IsScopeToken(string scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Length == 0)
        {
            return false;
        }

        foreach (char c in scope)
        {
            if (!(c == '\x21' || c is >= '\x23' and <= '\x5B' || c is >= '\x5D' and <= '\x7E'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads the authority: an absolute <c>http</c> or <c>https</c> address without user information, query or fragment.</summary>
    /// <param name="text">The authority as published, trimmed.</param>
    /// <param name="authority">The address.</param>
    /// <returns><see langword="true"/> when the authority is usable.</returns>
    private static bool TryParseAuthority(string text, [NotNullWhen(true)] out Uri? authority)
    {
        authority = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed)
            || parsed.Scheme is not ("http" or "https")
            || string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || text.Contains('?', StringComparison.Ordinal)
            || text.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        authority = parsed;
        return true;
    }

    /// <summary>A text trimmed, or <see langword="null"/> when it is absent, empty or white space.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The trimmed text, or <see langword="null"/>.</returns>
    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
