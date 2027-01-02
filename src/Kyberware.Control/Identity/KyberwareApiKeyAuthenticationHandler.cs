using System.Security.Claims;
using System.Text.Encodings.Web;

using Kyberware.Control.Infrastructure;
using Kyberware.Crypto;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Identity;

/// <summary>
/// Authenticates a control-plane API key: public prefix for the lookup, Argon2id for the
/// verification.
/// </summary>
/// <remarks>
/// <para>
/// The order matters. The prefix is not a secret and is indexed, so one lookup finds the candidate
/// row without hashing anything; only then is the presented value verified against the stored
/// Argon2id hash, and that comparison ends in
/// <see cref="System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
/// inside <see cref="Argon2PasswordHasher"/> — never in an <c>==</c>.
/// </para>
/// <para>
/// Every refusal of a checked key is the same refusal. An unknown prefix, a wrong secret, an expired key and a
/// suspended tenant all produce one message and one status, because telling them apart would turn the endpoint
/// into an oracle for which keys exist. When the attempts are used up, nobody checks the key, so the answer
/// (<see cref="KyberwareUncheckedKeyResultHandler"/>) is the same for each key too.
/// </para>
/// <para>
/// Nothing here logs the presented value, the <c>Authorization</c> header or the caller's address.
/// The non-secret prefix is the identifier that appears in logs and in the audit trail.
/// </para>
/// </remarks>
public sealed class KyberwareApiKeyAuthenticationHandler
    : AuthenticationHandler<KyberwareKeyAuthenticationOptions>
{
    private const string Refused = "The credential was refused.";

    private readonly KyberwareCredentialStore _store;
    private readonly KyberwareCredentialCache _cache;
    private readonly KyberwareAuthAttemptLimiter _limiter;
    private readonly KyberwareKeyCheckGate _gate;
    private readonly KyberwareDecoyCredential _decoy;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the handler.</summary>
    /// <param name="options">Scheme options monitor.</param>
    /// <param name="logger">Logger factory.</param>
    /// <param name="encoder">URL encoder.</param>
    /// <param name="store">Cross-tenant credential lookup.</param>
    /// <param name="cache">Short-lived verification cache.</param>
    /// <param name="limiter">The authentication attempt limiter.</param>
    /// <param name="gate">The places for the calculations of all networks.</param>
    /// <param name="decoy">Hash verified against when no candidate row exists.</param>
    /// <param name="timeProvider">Clock used for expiry and for the last-used stamp.</param>
    public KyberwareApiKeyAuthenticationHandler(
        IOptionsMonitor<KyberwareKeyAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        KyberwareCredentialStore store,
        KyberwareCredentialCache cache,
        KyberwareAuthAttemptLimiter limiter,
        KyberwareKeyCheckGate gate,
        KyberwareDecoyCredential decoy,
        TimeProvider timeProvider)
        : base(options, logger, encoder)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(decoy);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _store = store;
        _cache = cache;
        _limiter = limiter;
        _gate = gate;
        _decoy = decoy;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? presented = KyberwareKeyCredentialReader.Read(Request, Options.HeaderName);

        if (presented is null)
        {
            // No credential of this kind at all: not a failure, just nothing to say. Another scheme
            // may still authenticate the request, and the fallback policy denies it if none does.
            return AuthenticateResult.NoResult();
        }

        if (!KyberwareKeyCredentialReader.TryReadPrefix(presented, Options.KeyName, out string prefix))
        {
            return AuthenticateResult.Fail(Refused);
        }

        if (_cache.TryGet(Scheme.Name, presented, out ApiKeyCandidate? cached) && cached is not null)
        {
            if (cached.ExpiresAt is DateTimeOffset cachedExpiry && cachedExpiry <= _timeProvider.GetUtcNow())
            {
                _cache.InvalidateKey(cached.KeyId);
                return AuthenticateResult.Fail(Refused);
            }

            if (string.Equals(cached.TenantStatus, TenantStatuses.Active, StringComparison.Ordinal)
                && KyberwareRoles.IsKnown(cached.Role))
            {
                return Success(cached, prefix);
            }

            _cache.InvalidateKey(cached.KeyId);
        }

        bool isChecked = false;
        KeyCheckResult<ApiKeyCandidate> result = await _cache.CheckOnceAsync<ApiKeyCandidate>(
            Scheme.Name,
            presented,
            async (check, cancellationToken) =>
            {
                KeyCheckResult<ApiKeyCandidate> found = await CheckAsync(check, presented, prefix, cancellationToken);
                isChecked = found.Candidate is not null;

                return found;
            },
            Context.RequestAborted);

        if (result.IsBusy)
        {
            Context.Features.Set(new KyberwareUncheckedKey(Scheme.Name, IsBusy: true));
        }

        if (result.Candidate is not { } candidate)
        {
            return AuthenticateResult.Fail(Refused);
        }

        if (isChecked)
        {
            // Not a part of the check: a database that permits no write must not cost each request an attempt. Other
            // requests can use this check too, so the note does not depend on the client of this request.
            await _store.TouchApiKeyAsync(candidate.KeyId, _timeProvider.GetUtcNow(), CancellationToken.None);
        }

        return Success(candidate, prefix);
    }

    /// <summary>Checks a key that is not in the cache.</summary>
    /// <param name="check">This check, for the queue of the gate.</param>
    /// <param name="presented">The key as received.</param>
    /// <param name="prefix">Its non-secret prefix.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the check found.</returns>
    private async Task<KeyCheckResult<ApiKeyCandidate>> CheckAsync(KeyCheck check, string presented, string prefix, CancellationToken cancellationToken)
    {
        if (!await _limiter.TryAcquireAsync(
                KyberwareKeyCredentialReader.AddressPrefix(Context.Connection.RemoteIpAddress),
                prefix,
                cancellationToken))
        {
            Logger.LogWarning(
                "Authentication attempts exhausted for key prefix {KeyPrefix}.", prefix);

            Context.Features.Set(new KyberwareUncheckedKey(Scheme.Name));
            return default;
        }

        ApiKeyCandidate? candidate = await _store.FindApiKeyAsync(prefix, cancellationToken);

        // The verification runs even when the prefix is unknown, against a hash that cannot match,
        // so that a present key and an absent one take the same time to refuse.
        bool? verified = await _gate.RunAsync(check, () => ApiKeyHasher.Verify(presented, candidate?.Hash ?? _decoy.Hash));

        if (candidate is null || verified != true)
        {
            return new KeyCheckResult<ApiKeyCandidate>(Candidate: null, IsBusy: verified is null);
        }

        if (candidate.ExpiresAt is DateTimeOffset expiry && expiry <= _timeProvider.GetUtcNow())
        {
            if (Logger.IsEnabled(LogLevel.Information))
            {
                Logger.LogInformation("Expired API key presented, prefix {KeyPrefix}.", prefix);
            }

            return default;
        }

        if (!string.Equals(candidate.TenantStatus, TenantStatuses.Active, StringComparison.Ordinal))
        {
            if (Logger.IsEnabled(LogLevel.Information))
            {
                Logger.LogInformation(
                    "API key {KeyPrefix} belongs to a tenant that is not active.", prefix);
            }

            return default;
        }

        if (!KyberwareRoles.IsKnown(candidate.Role))
        {
            // A role this build does not understand grants nothing, so the credential is refused
            // rather than admitted with an empty set of capabilities.
            Logger.LogWarning(
                "API key {KeyPrefix} carries the unknown role {Role}.", prefix, candidate.Role);

            return default;
        }

        return new KeyCheckResult<ApiKeyCandidate>(candidate);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The challenge names the scheme without echoing anything the caller sent, and carries no
    /// <c>realm</c>: a realm string is a free hint about what lives behind the endpoint.
    /// </remarks>
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = KyberwareKeyAuthenticationOptions.BearerScheme;
        return Task.CompletedTask;
    }

    private AuthenticateResult Success(ApiKeyCandidate candidate, string prefix)
    {
        List<Claim> claims =
        [
            new(KyberwareClaimTypes.TenantId, candidate.TenantId.ToString()),
            new(KyberwareClaimTypes.TenantCreatedAt, candidate.TenantCreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            new(KyberwareClaimTypes.ActorId, candidate.KeyId.ToString()),
            new(KyberwareClaimTypes.ActorType, KyberwareCaller.ApiKeyActor),
            new(KyberwareClaimTypes.Role, candidate.Role),
            new(KyberwareClaimTypes.KeyPrefix, prefix),
        ];

        foreach (string scope in candidate.Scopes)
        {
            if (!string.IsNullOrWhiteSpace(scope))
            {
                claims.Add(new Claim(KyberwareClaimTypes.Scope, scope));
            }
        }

        ClaimsPrincipal principal = new(new ClaimsIdentity(claims, Scheme.Name));

        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
