using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The profile a command runs with once flags, environment variables and <c>config.json</c> have
/// been applied: its name, the server, the credential and where the credential came from.
/// </summary>
/// <param name="Name">The profile name.</param>
/// <param name="Server">The normalised server address (see <see cref="ServerAddress"/>).</param>
/// <param name="Credential">
/// The API key to send, or <see langword="null"/> when there is none or a token session sends the tokens of
/// <see cref="Tokens"/>.
/// </param>
/// <param name="CredentialSource">
/// Where the credential came from, as shown to the user: <see cref="EnvironmentSource"/>, the name of
/// a credential store (also for a token session), or <see cref="NoCredential"/>.
/// </param>
/// <param name="Settings">The profile in <c>config.json</c>, or <see langword="null"/> when there is none.</param>
/// <remarks><see cref="ToString"/> leaves the credential and the token source out.</remarks>
internal sealed record ResolvedProfile(
    string Name,
    Uri Server,
    string? Credential,
    string CredentialSource,
    ProfileSettings? Settings)
{
    /// <summary>The credential source when the key comes from <c>KYBERWARE_API_KEY</c>.</summary>
    public const string EnvironmentSource = CliEnvironment.ApiKeyVariable;

    /// <summary>The credential source when there is no credential.</summary>
    public const string NoCredential = "none";

    /// <summary>
    /// The token source of a token session (single sign-on), which hands out and renews the sign-in token of every
    /// request; <see langword="null"/> for an API key or no credential.
    /// </summary>
    public IAccessTokenSource? Tokens { get; init; }

    /// <summary>
    /// The kind of credential: <see cref="CredentialKind.Token"/> with <see cref="Tokens"/>, else
    /// <see cref="CredentialKind.ApiKey"/> with <see cref="Credential"/>, else <see cref="CredentialKind.None"/>.
    /// </summary>
    public CredentialKind Kind =>
        Tokens is not null ? CredentialKind.Token : Credential is not null ? CredentialKind.ApiKey : CredentialKind.None;

    /// <summary>Whether the credential comes from <c>KYBERWARE_API_KEY</c> rather than a store.</summary>
    public bool CredentialFromEnvironment => string.Equals(CredentialSource, EnvironmentSource, StringComparison.Ordinal);

    /// <summary>Describes the profile without the credential.</summary>
    /// <returns>The name, the server and the credential source.</returns>
    public override string ToString() =>
        "ResolvedProfile { Name = " + Name
        + ", Server = " + ServerAddress.Format(Server)
        + ", CredentialSource = " + CredentialSource
        + " }";
}
