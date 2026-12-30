using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>What <c>kyberware login</c> decided before a single sign-on starts.</summary>
/// <param name="ProfileName">The profile that signs in.</param>
/// <param name="Existing">The profile as <c>config.json</c> describes it, or <see langword="null"/> for a new one.</param>
/// <param name="Config">The loaded configuration, updated and saved by the sign-in.</param>
/// <param name="Server">The normalised server address.</param>
/// <param name="ServerAddress">The server address as it is stored and shown.</param>
/// <param name="Method">How the sign-in runs.</param>
/// <param name="Port">The value of <c>--port</c>, or <see langword="null"/>.</param>
/// <param name="Audience">The value of <c>--audience</c>, trimmed, or <see langword="null"/>.</param>
/// <param name="StoreKind">The value of <c>--credential-store</c>, or <see langword="null"/>.</param>
/// <param name="CurrentBefore">The current profile before the sign-in, for the current-profile rule of part 4.</param>
/// <param name="NamedForThisRun">Whether <c>--profile</c> or <c>KYBERWARE_PROFILE</c> chose the profile.</param>
/// <param name="FirstProfile">Whether the configuration held no profile before the sign-in.</param>
internal sealed record OidcLoginRequest(
    string ProfileName,
    ProfileSettings? Existing,
    CliConfig Config,
    Uri Server,
    string ServerAddress,
    SignInMethod Method,
    int? Port,
    string? Audience,
    string? StoreKind,
    string? CurrentBefore,
    bool NamedForThisRun,
    bool FirstProfile);
