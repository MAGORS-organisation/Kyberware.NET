using System.Globalization;
using System.Text.Json;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>The tokens of a token endpoint answer, checked: a Bearer JWT access token, an optional refresh token and ID token.</summary>
/// <param name="AccessToken">The access token, a header-safe JWT.</param>
/// <param name="RefreshToken">The refresh token, printable ASCII, or <see langword="null"/>.</param>
/// <param name="IdToken">The ID token, only to be checked and read, or <see langword="null"/>.</param>
/// <param name="ExpiresAt">When the access token expires, or <see langword="null"/> when it is not known.</param>
/// <remarks><see cref="ToString"/> leaves every token out.</remarks>
internal sealed record OidcTokens(string AccessToken, string? RefreshToken, string? IdToken, DateTimeOffset? ExpiresAt)
{
    /// <summary>The longest <c>expires_in</c> that is believed: ten years, in seconds.</summary>
    private const long MaxExpiresIn = 315_360_000;

    /// <summary>Describes the tokens without them.</summary>
    /// <returns>When the access token expires and whether there is a refresh token.</returns>
    public override string ToString() =>
        "OidcTokens { ExpiresAt = " + (ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? "unknown")
        + ", HasRefreshToken = " + (RefreshToken is null ? "false" : "true") + " }";

    /// <summary>Reads and checks a token answer (oidc spec §1.6 checks 1 to 6).</summary>
    /// <param name="answer">A 2xx answer of the token endpoint.</param>
    /// <param name="receivedAt">When the answer arrived, the start of <c>expires_in</c>.</param>
    /// <param name="server">The server's single sign-on settings, for the hints.</param>
    /// <param name="previousRefreshToken">
    /// The refresh token of the session being renewed, kept when the answer carries none (RFC 6749 §6), or
    /// <see langword="null"/> for a sign-in.
    /// </param>
    /// <returns>The tokens.</returns>
    /// <exception cref="CliException">A check failed (exit code <see cref="ExitCodes.InvalidData"/>).</exception>
    public static OidcTokens Read(OidcFormAnswer answer, DateTimeOffset receivedAt, ServerSignIn server, string? previousRefreshToken) =>
        Read(answer, receivedAt, server, previousRefreshToken, checkSize: true);

    /// <summary>Reads and checks a token answer, with or without the size check.</summary>
    /// <param name="answer">A 2xx answer of the token endpoint.</param>
    /// <param name="receivedAt">When the answer arrived.</param>
    /// <param name="server">The server's single sign-on settings, for the hints.</param>
    /// <param name="previousRefreshToken">The refresh token kept when the answer carries none, or <see langword="null"/>.</param>
    /// <param name="checkSize">
    /// Whether tokens too long to store fail (check 5); a renewal uses such tokens anyway and only notes that they
    /// could not be stored.
    /// </param>
    /// <param name="signInAgainHint">
    /// For a renewal, the hint when the new token is for another audience than the recorded sign-in; <see langword="null"/>
    /// for a sign-in.
    /// </param>
    /// <returns>The tokens.</returns>
    /// <exception cref="CliException">
    /// A check failed (exit code <see cref="ExitCodes.InvalidData"/>), or the access token is for another audience (exit
    /// code <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    public static OidcTokens Read(
        OidcFormAnswer answer,
        DateTimeOffset receivedAt,
        ServerSignIn server,
        string? previousRefreshToken,
        bool checkSize,
        string? signInAgainHint = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(server);

        JsonElement body = answer.Body ?? default;
        string clientId = OidcText.Shown(server.ClientId);

        string? access = OidcJson.String(body, "access_token");
        if (string.IsNullOrEmpty(access))
        {
            throw new CliException(
                "The identity provider's answer carries no access token.",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to check client " + clientId + ".");
        }

        if (TokenType(body) is { } type && !string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(
                "The identity provider issued a " + OidcText.Shown(type) + " token, but the Kyberware server accepts only Bearer tokens.",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to issue Bearer access tokens for client " + clientId + ".");
        }

        if (!KyberwareApiClient.IsHeaderSafe(access) || !JwtPayload.LooksLikeJwt(access))
        {
            string audience = server.Audience.Length == 0 ? "the Kyberware server" : "the audience " + OidcText.Shown(server.Audience)
                + " (some providers do that only when an API with that identifier is registered)";
            throw new CliException(
                "The identity provider issued an access token that is not a signed JWT, and the Kyberware server accepts only JWT"
                    + " access tokens.",
                ExitCodes.InvalidData,
                "Ask the identity provider's administrator to issue JWT access tokens for " + audience + ".");
        }

        IReadOnlyList<string> audiences = JwtPayload.TryRead(access, out JsonElement payload) ? JwtPayload.Audiences(payload) : [];
        if (server.Audience.Length > 0 && !audiences.Any(audience => SignInAudience.Same(audience, server.Audience)))
        {
            string expected = OidcText.Shown(server.Audience);
            throw new CliException(
                "The identity provider issued a token for "
                    + (audiences.Count == 0 ? "no audience" : string.Join(", ", audiences.Select(OidcText.Shown)))
                    + ", but " + (signInAgainHint is null ? "the server expects " : "the recorded sign-in is for ") + expected
                    + ". The CLI client did not use this token.",
                ExitCodes.Unauthorized,
                signInAgainHint ?? "Ask the identity provider's administrator to issue tokens for " + expected + " to client " + clientId
                    + ", or the server operator to set the audience the identity provider uses.");
        }

        string? refresh = OidcJson.String(body, "refresh_token") is { Length: > 0 } sent && CredentialSecrets.IsPrintableAscii(sent)
            ? sent
            : previousRefreshToken;

        int length = access.Length + (refresh?.Length ?? 0);
        if (checkSize && length > OidcConstants.MaxTokenCharacters)
        {
            throw TooLong(length);
        }

        return new OidcTokens(access, refresh, Present(OidcJson.String(body, "id_token")), ExpiryOf(body, access, receivedAt));
    }

    /// <summary>The failure for tokens too long to store.</summary>
    /// <param name="length">The length of the access and refresh token together.</param>
    /// <returns>The exception (exit code <see cref="ExitCodes.InvalidData"/>).</returns>
    public static CliException TooLong(int length) =>
        new(
            "The tokens from the identity provider are too long to store: " + DisplayFormat.Count(length) + " characters, and the"
                + " limit is " + DisplayFormat.Count(OidcConstants.MaxTokenCharacters) + ".",
            ExitCodes.InvalidData,
            "Ask the identity provider's administrator to issue smaller tokens, for example without group claims.");

    /// <summary>
    /// When the access token expires: the answer's <c>expires_in</c> (1 second to 10 years) after it arrived, else the
    /// access token's numeric <c>exp</c>, else not known.
    /// </summary>
    /// <param name="body">The answer.</param>
    /// <param name="access">The access token.</param>
    /// <param name="receivedAt">When the answer arrived.</param>
    /// <returns>The expiry, or <see langword="null"/>.</returns>
    private static DateTimeOffset? ExpiryOf(JsonElement body, string access, DateTimeOffset receivedAt)
    {
        if (OidcJson.Number(body, "expires_in") is long seconds and >= 1 and <= MaxExpiresIn)
        {
            return receivedAt + TimeSpan.FromSeconds(seconds);
        }

        if (JwtPayload.TryRead(access, out JsonElement payload)
            && payload.TryGetProperty("exp", out JsonElement exp)
            && exp.ValueKind == JsonValueKind.Number
            && exp.TryGetInt64(out long unix)
            && unix > 0
            && unix <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix);
        }

        return null;
    }

    /// <summary>The <c>token_type</c> as text: a string as it is, any other value as its JSON.</summary>
    /// <param name="body">The answer.</param>
    /// <returns>The type, or <see langword="null"/> when the answer has none.</returns>
    private static string? TokenType(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("token_type", out JsonElement type)
            || type.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return type.ValueKind == JsonValueKind.String ? type.GetString() : type.GetRawText();
    }

    /// <summary>A text, or <see langword="null"/> when it is empty.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    private static string? Present(string? text) => string.IsNullOrEmpty(text) ? null : text;
}
