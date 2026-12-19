using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// A single sign-on session without an identity provider, for the commands that need a token session
/// but not the real token source: it hands out <see cref="Current"/>, renews to <see cref="RenewTo"/>
/// after a 401, fails when a test sets a failure, and records every call with the log it was given.
/// </summary>
/// <remarks>
/// Safe for concurrent calls, as <see cref="IAccessTokenSource"/> requires: every member takes the same
/// lock. Like the real source it writes nothing itself; the only text it produces,
/// <see cref="RenewalNotice"/>, goes to the <see cref="TokenSourceLog.Notice"/> of the calling client.
/// </remarks>
internal sealed class FakeTokenSource : IAccessTokenSource
{
    /// <summary>The token a fresh source hands out: JWT-shaped, three base64url parts.</summary>
    public const string AccessToken =
        "eyJhbGciOiJub25lIiwidHlwIjoiSldUIn0"
        + ".eyJzdWIiOiJmYWtlLWFjY2VzcyIsImt5YmVyd2FyZV9yb2xlIjoib3duZXIifQ"
        + ".ZmFrZS1zaWduYXR1cmUtb2YtdGhlLWFjY2Vzcy10b2tlbg";

    /// <summary>The token a renewal hands out by default: JWT-shaped, three base64url parts.</summary>
    public const string RenewedAccessToken =
        "eyJhbGciOiJub25lIiwidHlwIjoiSldUIn0"
        + ".eyJzdWIiOiJmYWtlLXJlbmV3ZWQiLCJreWJlcndhcmVfcm9sZSI6Im93bmVyIn0"
        + ".ZmFrZS1zaWduYXR1cmUtb2YtdGhlLXJlbmV3ZWQtdG9rZW4";

    /// <summary>Guards every field below.</summary>
    private readonly Lock _gate = new();

    /// <summary>The token passed to every <see cref="RenewAsync"/> call, in order.</summary>
    private readonly List<string> _rejected = [];

    /// <summary>The log passed to every call of either method, in order.</summary>
    private readonly List<TokenSourceLog> _logs = [];

    private string _current = AccessToken;
    private string? _renewTo = RenewedAccessToken;
    private CliException? _getFailure;
    private CliException? _renewFailure;
    private string? _renewalNotice;
    private int _getCalls;
    private int _renewCalls;

    /// <summary>What <see cref="GetAsync"/> returns; <see cref="AccessToken"/> until a test or a renewal changes it.</summary>
    public string Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }

        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            lock (_gate)
            {
                _current = value;
            }
        }
    }

    /// <summary>
    /// What <see cref="RenewAsync"/> returns, which then becomes <see cref="Current"/>;
    /// <see cref="RenewedAccessToken"/> by default, <see langword="null"/> for a renewal that fails, so the
    /// 401 stands.
    /// </summary>
    public string? RenewTo
    {
        get
        {
            lock (_gate)
            {
                return _renewTo;
            }
        }

        set
        {
            lock (_gate)
            {
                _renewTo = value;
            }
        }
    }

    /// <summary>The failure every <see cref="GetAsync"/> call ends with while it is set, as the same instance.</summary>
    public CliException? GetFailure
    {
        get
        {
            lock (_gate)
            {
                return _getFailure;
            }
        }

        set
        {
            lock (_gate)
            {
                _getFailure = value;
            }
        }
    }

    /// <summary>The failure every <see cref="RenewAsync"/> call ends with while it is set, as the same instance.</summary>
    public CliException? RenewFailure
    {
        get
        {
            lock (_gate)
            {
                return _renewFailure;
            }
        }

        set
        {
            lock (_gate)
            {
                _renewFailure = value;
            }
        }
    }

    /// <summary>
    /// A renewal note: when set, the next <see cref="RenewAsync"/> call that hands out a token writes it
    /// to the <see cref="TokenSourceLog.Notice"/> it was given and clears it, as the real source reports a
    /// renewal that could not be stored.
    /// </summary>
    public string? RenewalNotice
    {
        get
        {
            lock (_gate)
            {
                return _renewalNotice;
            }
        }

        set
        {
            lock (_gate)
            {
                _renewalNotice = value;
            }
        }
    }

    /// <summary>How often <see cref="GetAsync"/> was called, failed calls included.</summary>
    public int GetCalls
    {
        get
        {
            lock (_gate)
            {
                return _getCalls;
            }
        }
    }

    /// <summary>How often <see cref="RenewAsync"/> was called, failed calls included.</summary>
    public int RenewCalls
    {
        get
        {
            lock (_gate)
            {
                return _renewCalls;
            }
        }
    }

    /// <summary>The token each <see cref="RenewAsync"/> call was given as rejected, in order.</summary>
    public IReadOnlyList<string> Rejected
    {
        get
        {
            lock (_gate)
            {
                return _rejected.ToArray();
            }
        }
    }

    /// <summary>The log each call of <see cref="GetAsync"/> or <see cref="RenewAsync"/> was given, in call order.</summary>
    public IReadOnlyList<TokenSourceLog> Logs
    {
        get
        {
            lock (_gate)
            {
                return _logs.ToArray();
            }
        }
    }

    /// <summary>Hands out <see cref="Current"/>, or ends with <see cref="GetFailure"/> while it is set.</summary>
    /// <param name="log">Where the calling client wants the source's lines; recorded in <see cref="Logs"/>.</param>
    /// <param name="cancellationToken">Ends the call before anything is recorded once it is cancelled.</param>
    /// <returns>The token to send now.</returns>
    public Task<string> GetAsync(TokenSourceLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string>(cancellationToken);
        }

        lock (_gate)
        {
            _getCalls++;
            _logs.Add(log);
            return _getFailure is { } failure
                ? Task.FromException<string>(failure)
                : Task.FromResult(_current);
        }
    }

    /// <summary>
    /// Renews after a 401: records the rejected token, then ends with <see cref="RenewFailure"/> while it
    /// is set, or hands out <see cref="RenewTo"/>, which becomes <see cref="Current"/>; a token handed out
    /// also writes a pending <see cref="RenewalNotice"/> to the log's notice.
    /// </summary>
    /// <param name="rejected">The token the server refused.</param>
    /// <param name="log">Where the calling client wants the source's lines; recorded in <see cref="Logs"/>.</param>
    /// <param name="cancellationToken">Ends the call before anything is recorded once it is cancelled.</param>
    /// <returns>The new token, or <see langword="null"/> when <see cref="RenewTo"/> is.</returns>
    public Task<string?> RenewAsync(string rejected, TokenSourceLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rejected);
        ArgumentNullException.ThrowIfNull(log);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        string? renewed;
        string? notice = null;
        lock (_gate)
        {
            _renewCalls++;
            _rejected.Add(rejected);
            _logs.Add(log);
            if (_renewFailure is { } failure)
            {
                return Task.FromException<string?>(failure);
            }

            renewed = _renewTo;
            if (renewed is not null)
            {
                _current = renewed;
                notice = _renewalNotice;
                _renewalNotice = null;
            }
        }

        // Outside the lock: the client's notice may write to a console or queue the line for a panel.
        if (notice is not null)
        {
            log.Notice?.Invoke(notice);
        }

        return Task.FromResult(renewed);
    }
}
