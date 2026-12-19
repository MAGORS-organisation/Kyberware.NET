namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The fixed values of single sign-on (OIDC): the paths, scopes and grant names of the protocol, the layout of the
/// credential store entries, and the limits and timeouts of the sign-in.
/// </summary>
internal static class OidcConstants
{
    /// <summary>The anonymous route of the Kyberware server that publishes its single sign-on settings.</summary>
    public const string AuthConfigPath = "/api/v1/auth/config";

    /// <summary>What follows the authority in the address of the identity provider's discovery document.</summary>
    public const string DiscoverySuffix = "/.well-known/openid-configuration";

    /// <summary>The path of the loopback redirect address, <c>http://127.0.0.1:&lt;port&gt;/callback</c>.</summary>
    public const string CallbackPath = "/callback";

    /// <summary>The scope that makes a sign-in an OpenID Connect sign-in, with an ID token and a nonce.</summary>
    public const string OpenIdScope = "openid";

    /// <summary>The scope most identity providers need before they issue a refresh token.</summary>
    public const string OfflineAccessScope = "offline_access";

    /// <summary>The grant type of the device flow (RFC 8628).</summary>
    public const string DeviceCodeGrant = "urn:ietf:params:oauth:grant-type:device_code";

    /// <summary>The server's default claim that carries the role.</summary>
    public const string DefaultRoleClaim = "kyberware_role";

    /// <summary>The suffix of the head entry, <c>&lt;profile&gt;.oidc</c>.</summary>
    public const string HeadSuffix = "oidc";

    /// <summary>The start of the suffix of a chunk entry, <c>&lt;profile&gt;.oidc-1</c> to <c>&lt;profile&gt;.oidc-8</c>.</summary>
    public const string ChunkSuffixPrefix = "oidc-";

    /// <summary>The most chunks a stored sign-in has.</summary>
    public const int MaxChunks = 8;

    /// <summary>The most waits for the refresh lock, <see cref="RefreshLockPoll"/> each: 2 minutes.</summary>
    public const int RefreshLockPolls = 1200;

    /// <summary>The longest request the loopback listener reads up to its empty line, in bytes.</summary>
    public const int MaxCallbackRequestBytes = 8192;

    /// <summary>The most connections the loopback listener handles at once; more are closed at once.</summary>
    public const int MaxConcurrentConnections = 16;

    /// <summary>The largest document read from the identity provider, in bytes.</summary>
    public const int MaxDocumentBytes = 1024 * 1024;

    /// <summary>The lowest port <c>--port</c> accepts.</summary>
    public const int MinPort = 1024;

    /// <summary>The highest port <c>--port</c> accepts.</summary>
    public const int MaxPort = 65535;

    /// <summary>The longest text of the identity provider shown in the terminal, in characters.</summary>
    public const int MaxShownText = 200;

    /// <summary>How long the CLI waits for the browser's answer.</summary>
    public static readonly TimeSpan CallbackTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The longest a device code is waited for, whatever the identity provider says.</summary>
    public static readonly TimeSpan DeviceTimeoutCap = TimeSpan.FromMinutes(15);

    /// <summary>How long before its expiry an access token is renewed.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromSeconds(60);

    /// <summary>The wait between two attempts to take the refresh lock.</summary>
    public static readonly TimeSpan RefreshLockPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>How long <c>kyberware logout</c> waits for the identity provider to revoke a token.</summary>
    public static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How long the loopback listener waits for a connection to send its request.</summary>
    public static readonly TimeSpan ConnectionReadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest slice of the tokens one chunk entry holds: the credential store limit less the generation and
    /// its separator (9 characters), at most 1,900.
    /// </summary>
    public static int ChunkLength => Math.Min(1900, CredentialSecrets.MaxLength - 9);

    /// <summary>The longest access and refresh token together that can be stored.</summary>
    public static int MaxTokenCharacters => MaxChunks * ChunkLength;
}
