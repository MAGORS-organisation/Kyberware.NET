using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Hands out the access token of a profile that signs in with single sign-on, and renews it with its refresh token
/// 60 seconds before it expires or once after the server refused it.
/// </summary>
/// <remarks>
/// <para>
/// The stored sign-in is read on the first request, not when the source is created. One renewal runs at a time per
/// source (a semaphore) and per profile across processes (the <see cref="RefreshLock"/>), and every renewal reads
/// the store again first: another command may have renewed meanwhile, and a rotated refresh token works only once.
/// A renewed sign-in is written back to the same store; a failure to store it is a note, and the new token is used.
/// </para>
/// <para>
/// The source never writes to the console: its <c>--verbose</c> lines (the identity provider requests and the
/// still-valid line) go to <see cref="TokenSourceLog.Verbose"/> and its renewal notes to
/// <see cref="TokenSourceLog.Notice"/> of the call that renews. No token ever appears in a line or a message.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The semaphore never allocates a wait handle (only WaitAsync and Release are used), so it holds nothing to"
        + " dispose; the source lives as long as the command.")]
internal sealed class OidcTokenSource : IAccessTokenSource, IOidcSessionInfo
{
    /// <summary>One renewal at a time; concurrent callers wait for it and then use its token.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The profile's entries in its credential store.</summary>
    private readonly OidcSessionStore _store;

    /// <summary>The profile name.</summary>
    private readonly string _profile;

    /// <summary>The profile as <c>config.json</c> describes it.</summary>
    private readonly ProfileSettings _settings;

    /// <summary>Whether the profile's keyring resolved to the fallback file, so its sign-in is out of reach.</summary>
    private readonly bool _keyringUnreachable;

    /// <summary>The HTTP client of the process, for the token endpoint.</summary>
    private readonly HttpClient _http;

    /// <summary>The clock.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Waits between two attempts to take the refresh lock.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>The configuration directory, which holds the lock files.</summary>
    private readonly string _configDirectory;

    /// <summary>The session in memory, or <see langword="null"/> before the first request.</summary>
    private OidcSession? _session;

    /// <summary>Creates the source; reads nothing.</summary>
    /// <param name="store">The profile's entries in the credential store its settings name.</param>
    /// <param name="profileName">The profile name.</param>
    /// <param name="settings">The profile, with <c>sign_in: oidc</c>.</param>
    /// <param name="keyringUnreachable">
    /// Whether the profile records the keyring and the keyring resolved to the fallback file in this session.
    /// </param>
    /// <param name="http">The HTTP client of the process; the source does not own it.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="delay">Waits between two attempts to take the refresh lock.</param>
    /// <param name="configDirectory">The configuration directory.</param>
    public OidcTokenSource(
        OidcSessionStore store,
        string profileName,
        ProfileSettings settings,
        bool keyringUnreachable,
        HttpClient http,
        TimeProvider clock,
        Func<TimeSpan, CancellationToken, Task> delay,
        string configDirectory)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(profileName);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(delay);
        ArgumentException.ThrowIfNullOrEmpty(configDirectory);

        _store = store;
        _profile = profileName;
        _settings = settings;
        _keyringUnreachable = keyringUnreachable;
        _http = http;
        _clock = clock;
        _delay = delay;
        _configDirectory = configDirectory;
    }

    /// <summary>The hint that sends the user through <c>kyberware login</c> for this profile again.</summary>
    private string SignInAgainHint => "Sign in again with `kyberware login" + CliContext.ProfileFlag(_profile) + "`.";

    /// <inheritdoc/>
    public async Task<string> GetAsync(TokenSourceLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);

        if (Volatile.Read(ref _session) is { } known && IsFresh(known))
        {
            return known.AccessToken;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            OidcSession current = Volatile.Read(ref _session) ?? await LoadAsync(cancellationToken);
            if (IsFresh(current))
            {
                return current.AccessToken;
            }

            Renewal renewal;
            try
            {
                renewal = await RenewLockedAsync(current, log, cancellationToken);
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.ServerError && Latest(current) is { ExpiresAt: { } end } latest && end > Now)
            {
                // Renewing early is an optimisation: the token still works.
                log.Verbose?.Invoke(
                    "The identity provider could not be reached; the current sign-in token is still valid until "
                    + DisplayFormat.Timestamp(end, _clock.LocalTimeZone) + ".");
                return latest.AccessToken;
            }

            if (renewal.Session is { } renewed)
            {
                return renewed.AccessToken;
            }

            if (renewal.NoRefreshToken && Latest(current) is { ExpiresAt: { } until } still && until > Now)
            {
                return still.AccessToken;
            }

            throw renewal.Failure!;
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<string?> RenewAsync(string rejected, TokenSourceLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rejected);
        ArgumentNullException.ThrowIfNull(log);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            OidcSession current = Volatile.Read(ref _session) ?? await LoadAsync(cancellationToken);
            if (!string.Equals(current.AccessToken, rejected, StringComparison.Ordinal))
            {
                // Another request renewed the token meanwhile.
                return current.AccessToken;
            }

            Renewal renewal = await RenewLockedAsync(current, log, cancellationToken);
            return renewal.Session?.AccessToken;
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <inheritdoc/>
    public Task<OidcSessionView?> DescribeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _session) is not { } session)
        {
            return Task.FromResult<OidcSessionView?>(null);
        }

        string? role = JwtPayload.TryRead(session.AccessToken, out JsonElement payload) ? JwtPayload.Role(payload) : null;
        return Task.FromResult<OidcSessionView?>(new OidcSessionView(
            _settings.Oidc?.Account,
            _settings.Oidc?.Issuer,
            role,
            session.ExpiresAt,
            session.RefreshToken is not null));
    }

    /// <summary>The current instant.</summary>
    private DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>Whether a session's access token is good for more than <see cref="OidcConstants.RenewBefore"/>, or never expires.</summary>
    /// <param name="session">The session.</param>
    /// <returns><see langword="true"/> when it needs no renewal.</returns>
    private bool IsFresh(OidcSession session) => session.ExpiresAt is not { } end || end > Now + OidcConstants.RenewBefore;

    /// <summary>The session in memory now, which a renewal that read the store may have replaced.</summary>
    /// <param name="fallback">The session to use when none is in memory.</param>
    /// <returns>The session.</returns>
    private OidcSession Latest(OidcSession fallback) => Volatile.Read(ref _session) ?? fallback;

    /// <summary>
    /// Reads the session on first use, after checking the settings: signed in, complete, and a keyring in reach. Entries
    /// that cannot be read are read once more under the refresh lock, as another command may be writing them.
    /// </summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The session, now in memory.</returns>
    /// <exception cref="CliException">There is no usable session (exit code <see cref="ExitCodes.Unauthorized"/>).</exception>
    private async Task<OidcSession> LoadAsync(CancellationToken cancellationToken)
    {
        string recorded = RecordedSessionId();
        _ = TokenEndpoint();
        if (_keyringUnreachable)
        {
            throw new CliException(
                "The sign-in of profile " + _profile + " is in the operating system keyring, which is not available in this session.",
                ExitCodes.Unauthorized,
                "Run the command where the keyring is available, for example in a desktop session, or set KYBERWARE_API_KEY.");
        }

        OidcSessionRead read = await _store.ReadAsync(cancellationToken);
        if (read.State == OidcSessionState.Unreadable
            && (read.HeadSessionId is null || string.Equals(read.HeadSessionId, recorded, StringComparison.Ordinal)))
        {
            using RefreshLock fileLock = await RefreshLock.AcquireAsync(_configDirectory, _profile, _delay, cancellationToken);
            read = await _store.ReadAsync(cancellationToken);
        }

        OidcSession session = Checked(read, recorded);
        Volatile.Write(ref _session, session);
        return session;
    }

    /// <summary>
    /// Renews the token while holding the semaphore: takes the refresh lock, reads the store again, adopts a token
    /// another command renewed meanwhile, and otherwise asks the token endpoint with the refresh token.
    /// </summary>
    /// <param name="current">The session the caller found in memory.</param>
    /// <param name="log">The callbacks of the calling client.</param>
    /// <param name="cancellationToken">Cancels the lock, the read and the request.</param>
    /// <returns>The renewed session, or why the sign-in ended.</returns>
    /// <exception cref="CliException">
    /// The identity provider could not be reached or answered outside the protocol, the lock was not taken in time
    /// (exit code <see cref="ExitCodes.ServerError"/>), the stored session is not usable (exit code
    /// <see cref="ExitCodes.Unauthorized"/>), or the new tokens fail their checks (exit code
    /// <see cref="ExitCodes.InvalidData"/>, or <see cref="ExitCodes.Unauthorized"/> for another audience).
    /// </exception>
    private async Task<Renewal> RenewLockedAsync(OidcSession current, TokenSourceLog log, CancellationToken cancellationToken)
    {
        string recorded = RecordedSessionId();
        Uri tokenEndpoint = TokenEndpoint();

        using RefreshLock fileLock = await RefreshLock.AcquireAsync(_configDirectory, _profile, _delay, cancellationToken);
        OidcSession stored = Checked(await _store.ReadAsync(cancellationToken), recorded);
        Volatile.Write(ref _session, stored);
        if (!string.Equals(stored.AccessToken, current.AccessToken, StringComparison.Ordinal) && IsFresh(stored))
        {
            return new Renewal(stored, null, NoRefreshToken: false);
        }

        if (stored.RefreshToken is not { } refreshToken)
        {
            DateTimeOffset end = stored.ExpiresAt ?? Now;
            return new Renewal(
                null,
                new CliException(
                    "The sign-in of profile " + _profile + " ended at " + DisplayFormat.Timestamp(end, _clock.LocalTimeZone) + ".",
                    ExitCodes.Unauthorized,
                    SignInAgainHint),
                NoRefreshToken: true);
        }

        OidcSettings oidc = _settings.Oidc!;
        OidcHttp http = new(_http, log.Verbose);
        OidcFormAnswer answer = await http.PostFormAsync(
            tokenEndpoint,
            [
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("refresh_token", refreshToken),
                new KeyValuePair<string, string>("client_id", oidc.ClientId!),
            ],
            cancellationToken);

        if (!answer.IsSuccess)
        {
            if (answer.Error is "invalid_grant" or "invalid_client" or "unauthorized_client" || answer.Status is 400 or 401)
            {
                return new Renewal(
                    null,
                    new CliException(
                        "The identity provider ended the sign-in of profile " + _profile + ".",
                        ExitCodes.Unauthorized,
                        SignInAgainHint),
                    NoRefreshToken: false);
            }

            throw OidcHttp.StatusFailure(tokenEndpoint, HttpMethod.Post.Method, answer.Status);
        }

        OidcTokens tokens = OidcTokens.Read(answer, Now, ServerSignInOf(oidc, tokenEndpoint), refreshToken, checkSize: false, SignInAgainHint);
        OidcSession renewed = new(recorded, tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt);
        if (tokens.AccessToken.Length + (tokens.RefreshToken?.Length ?? 0) > OidcConstants.MaxTokenCharacters)
        {
            log.Notice?.Invoke(
                "The renewed sign-in of profile " + _profile + " is too long to store, so the next command will ask you to sign in again.");
        }
        else
        {
            try
            {
                // Not cancellable: the identity provider may have rotated the refresh token already.
                await _store.WriteAsync(renewed, CancellationToken.None);
            }
            catch (CliException ex)
            {
                log.Notice?.Invoke(
                    "The renewed sign-in of profile " + _profile + " could not be stored, so the next command may ask you to sign in"
                    + " again. " + ex.Message);
            }
        }

        Volatile.Write(ref _session, renewed);
        return new Renewal(renewed, null, NoRefreshToken: false);
    }

    /// <summary>A session read from the store, checked against the session id <c>config.json</c> records.</summary>
    /// <param name="read">What the store holds.</param>
    /// <param name="recorded">The recorded session id.</param>
    /// <returns>The session.</returns>
    /// <exception cref="CliException">There is no usable session (exit code <see cref="ExitCodes.Unauthorized"/>).</exception>
    private OidcSession Checked(OidcSessionRead read, string recorded)
    {
        if (read.State == OidcSessionState.None)
        {
            throw NotSignedIn();
        }

        if (read.HeadSessionId is { } head && !string.Equals(head, recorded, StringComparison.Ordinal))
        {
            throw new CliException(
                "The stored sign-in of profile " + _profile + " is not the one recorded for " + _settings.Server + ", so it is not used.",
                ExitCodes.Unauthorized,
                SignInAgainHint);
        }

        if (read is not { State: OidcSessionState.Read, Session: { } session })
        {
            throw new CliException("The stored sign-in of profile " + _profile + " cannot be read.", ExitCodes.Unauthorized, SignInAgainHint);
        }

        return session;
    }

    /// <summary>The session id <c>config.json</c> records.</summary>
    /// <returns>The session id.</returns>
    /// <exception cref="CliException">The profile is signed out (exit code <see cref="ExitCodes.Unauthorized"/>).</exception>
    private string RecordedSessionId() =>
        _settings.Oidc?.SessionId is { Length: > 0 } recorded ? recorded : throw NotSignedIn();

    /// <summary>The token endpoint the profile recorded; checks that the settings a renewal needs are complete.</summary>
    /// <returns>The token endpoint.</returns>
    /// <exception cref="CliException">
    /// The issuer, client id or token endpoint is missing (exit code <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    private Uri TokenEndpoint()
    {
        OidcSettings? oidc = _settings.Oidc;
        if (oidc is null
            || string.IsNullOrWhiteSpace(oidc.Issuer)
            || string.IsNullOrWhiteSpace(oidc.ClientId)
            || string.IsNullOrWhiteSpace(oidc.TokenEndpoint)
            || !Uri.TryCreate(oidc.TokenEndpoint, UriKind.Absolute, out Uri? endpoint)
            || endpoint.Scheme is not ("http" or "https"))
        {
            throw new CliException("The sign-in settings of profile " + _profile + " are incomplete.", ExitCodes.Unauthorized, SignInAgainHint);
        }

        return endpoint;
    }

    /// <summary>The failure for a profile without a stored sign-in.</summary>
    /// <returns>The exception (exit code <see cref="ExitCodes.Unauthorized"/>).</returns>
    private CliException NotSignedIn() =>
        new(
            "You are not signed in" + CliContext.ForProfile(_profile) + ": there is no stored sign-in.",
            ExitCodes.Unauthorized,
            "Sign in with `kyberware login" + CliContext.ProfileFlag(_profile) + "`.");

    /// <summary>
    /// The settings of a renewal, from what the profile recorded: the audience is empty when a hand-edited profile
    /// lost it.
    /// </summary>
    /// <param name="oidc">The recorded settings.</param>
    /// <param name="tokenEndpoint">The token endpoint, the authority when the issuer is not an address.</param>
    /// <returns>The settings.</returns>
    private static ServerSignIn ServerSignInOf(OidcSettings oidc, Uri tokenEndpoint)
    {
        Uri authority = Uri.TryCreate(oidc.Issuer, UriKind.Absolute, out Uri? issuer) ? issuer : tokenEndpoint;
        return new ServerSignIn(authority, oidc.ClientId ?? string.Empty, oidc.Audience?.Trim() ?? string.Empty, oidc.Scopes ?? []);
    }

    /// <summary>The outcome of a renewal.</summary>
    /// <param name="Session">The renewed or adopted session, or <see langword="null"/> when the sign-in ended.</param>
    /// <param name="Failure">Why the sign-in ended, or <see langword="null"/>.</param>
    /// <param name="NoRefreshToken">Whether it ended because there is no refresh token.</param>
    private sealed record Renewal(OidcSession? Session, CliException? Failure, bool NoRefreshToken);
}
