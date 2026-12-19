using Kyberware.Cli.Commands;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>What a sign-out of a single sign-on profile did.</summary>
/// <param name="Removal">What became of the stored sign-in.</param>
/// <param name="Revocation">What became of the sign-in at the identity provider.</param>
/// <param name="Problem">Why the revocation failed, as a lower-case phrase without a final period, or <see langword="null"/>.</param>
/// <param name="Store">The credential store that held the sign-in.</param>
internal sealed record OidcSignOutResult(StoredKeyRemoval Removal, OidcRevocation Revocation, string? Problem, ICredentialStore Store);
