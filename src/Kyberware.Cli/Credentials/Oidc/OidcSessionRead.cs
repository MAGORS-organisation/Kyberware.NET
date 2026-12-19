namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>What <see cref="OidcSessionStore.ReadAsync"/> found.</summary>
/// <param name="State">Whether a session was read.</param>
/// <param name="Session">The session when <see cref="State"/> is <see cref="OidcSessionState.Read"/>.</param>
/// <param name="HeadSessionId">The session id of the head entry when it parsed, also for an unreadable session.</param>
internal sealed record OidcSessionRead(OidcSessionState State, OidcSession? Session, string? HeadSessionId);
