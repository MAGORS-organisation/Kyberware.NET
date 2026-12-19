using System.Globalization;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>A stored sign-in: its session id, the access token, the refresh token and when the access token expires.</summary>
/// <param name="SessionId">The session id, 16 lower-case hexadecimal digits, which <c>config.json</c> records.</param>
/// <param name="AccessToken">The access token.</param>
/// <param name="RefreshToken">The refresh token, or <see langword="null"/>.</param>
/// <param name="ExpiresAt">When the access token expires, or <see langword="null"/> when it is not known.</param>
/// <remarks><see cref="ToString"/> never shows a token.</remarks>
internal sealed record OidcSession(string SessionId, string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt)
{
    /// <summary>Describes the session without its tokens.</summary>
    /// <returns>The session id, when the access token expires and whether there is a refresh token.</returns>
    public override string ToString() =>
        "OidcSession { SessionId = " + SessionId
        + ", ExpiresAt = " + (ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? "unknown")
        + ", HasRefreshToken = " + (RefreshToken is null ? "false" : "true") + " }";
}
