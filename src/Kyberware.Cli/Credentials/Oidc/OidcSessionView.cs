namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>A sign-in as <c>kyberware whoami</c> shows it; it holds no token.</summary>
/// <param name="Account">The account recorded at sign-in, or <see langword="null"/>.</param>
/// <param name="Issuer">The identity provider recorded at sign-in, or <see langword="null"/>.</param>
/// <param name="Role">The role of the access token's <c>kyberware_role</c> claim, or <see langword="null"/>.</param>
/// <param name="ExpiresAt">When the access token expires, or <see langword="null"/> when it is not known.</param>
/// <param name="Renews">Whether a refresh token is stored, so the sign-in renews itself.</param>
internal sealed record OidcSessionView(string? Account, string? Issuer, string? Role, DateTimeOffset? ExpiresAt, bool Renews);
