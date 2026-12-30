using System.Security.Claims;
using System.Text.Encodings.Web;

using Kyberware.Control.Infrastructure;
using Kyberware.Crypto;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Identity;

/// <summary>
/// Authenticates a key that ships inside a customer application.
/// </summary>
/// <remarks>
/// <para>
/// This is a separate scheme from the control-plane one, and that is the whole design. An SDK key is
/// distributed inside an APK and an IPA to every device that installs the application; it can be
/// pulled out of the binary with a hex editor, and the threat model assumes it has been. What
/// follows is that it must be incapable of doing damage, not merely unlikely to.
/// </para>
/// <para>
/// The principal this handler issues carries exactly one scope, <see cref="KyberwareScopes.SdkIngest"/>,
/// and no role at all. <see cref="KyberwarePolicies.SdkIngest"/> is the only policy that accepts this
/// scheme, and every configuration policy lists only the control-plane and OIDC schemes — so an
/// extracted key reaches <c>/v1/resolve</c> and <c>/v1/events</c> and is refused everywhere else by
/// the authorization stack, before a single claim is read. There is no code path in which a role
/// mix-up or a scope typo turns it into a credential that can write configuration.
/// </para>
/// <para>
/// The verification itself is the same as for a control-plane key: prefix lookup, Argon2id,
/// constant-time comparison, one shared attempt budget.
/// </para>
/// </remarks>
public sealed class KyberwareSdkKeyAuthenticationHandler
    : AuthenticationHandler<KyberwareKeyAuthenticationOptions>
{
    private const string Refused = "The credential was refused.";

    private readonly KyberwareCredentialStore _store;
    private readonly KyberwareCredentialCache _cache;
    private readonly KyberwareAuthAttemptLimiter _limiter;
    private readonly KyberwareKeyCheckGate _gate;
    private readonly KyberwareDecoyCredential _decoy;

    /// <summary>Creates the handler.</summary>
    /// <param name="options">Scheme options monitor.</param>
    /// <param name="logger">Logger factory.</param>
    /// <param name="encoder">URL encoder.</param>
    /// <param name="store">Cross-tenant credential lookup.</param>
    /// <param name="cache">Short-lived verification cache.</param>
    /// <param name="limiter">The authentication attempt limiter.</param>
    /// <param name="gate">The places for the calculations of all networks.</param>
    /// <param name="decoy">Hash verified against when no candidate row exists.</param>
    public KyberwareSdkKeyAuthenticationHandler(
        IOptionsMonitor<KyberwareKeyAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        KyberwareCredentialStore store,
        KyberwareCredentialCache cache,
        KyberwareAuthAttemptLimiter limiter,
        KyberwareKeyCheckGate gate,
        KyberwareDecoyCredential decoy)
        : base(options, logger, encoder)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(decoy);

        _store = store;
        _cache = cache;
        _limiter = limiter;
        _gate = gate;
        _decoy = decoy;
    }

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? presented = KyberwareKeyCredentialReader.Read(Request, Options.HeaderName);

        if (presented is null)
        {
            return AuthenticateResult.NoResult();
        }

        if (!KyberwareKeyCredentialReader.TryReadPrefix(presented, Options.KeyName, out string prefix))
        {
            return AuthenticateResult.Fail(Refused);
        }

        if (_cache.TryGet(Scheme.Name, presented, out SdkKeyCandidate? cached) && cached is not null)
        {
            if (string.Equals(cached.TenantStatus, TenantStatuses.Active, StringComparison.Ordinal))
            {
                return Success(cached, prefix);
            }

            _cache.InvalidateKey(cached.KeyId);
        }

        KeyCheckResult<SdkKeyCandidate> result = await _cache.CheckOnceAsync<SdkKeyCandidate>(
            Scheme.Name,
            presented,
            (check, cancellationToken) => CheckAsync(check, presented, prefix, cancellationToken),
            Context.RequestAborted);

        if (result.IsBusy)
        {
            Context.Features.Set(new KyberwareUncheckedKey(Scheme.Name, IsBusy: true));
        }

        return result.Candidate is { } candidate ? Success(candidate, prefix) : AuthenticateResult.Fail(Refused);
    }

    /// <summary>Checks a key that is not in the cache.</summary>
    /// <param name="check">This check, for the queue of the gate.</param>
    /// <param name="presented">The key as received.</param>
    /// <param name="prefix">Its non-secret prefix.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the check found.</returns>
    private async Task<KeyCheckResult<SdkKeyCandidate>> CheckAsync(KeyCheck check, string presented, string prefix, CancellationToken cancellationToken)
    {
        if (!await _limiter.TryAcquireAsync(
                KyberwareKeyCredentialReader.AddressPrefix(Context.Connection.RemoteIpAddress),
                prefix,
                cancellationToken))
        {
            Context.Features.Set(new KyberwareUncheckedKey(Scheme.Name));
            return default;
        }

        SdkKeyCandidate? candidate = await _store.FindSdkKeyAsync(prefix, cancellationToken);

        bool? verified = await _gate.RunAsync(check, () => ApiKeyHasher.Verify(presented, candidate?.Hash ?? _decoy.Hash));

        return verified == true && string.Equals(candidate?.TenantStatus, TenantStatuses.Active, StringComparison.Ordinal)
            ? new KeyCheckResult<SdkKeyCandidate>(candidate)
            : new KeyCheckResult<SdkKeyCandidate>(Candidate: null, IsBusy: verified is null);
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = KyberwareKeyAuthenticationOptions.BearerScheme;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Builds the deliberately impoverished principal an SDK key gets.
    /// </summary>
    /// <param name="candidate">The verified key row.</param>
    /// <param name="prefix">The non-secret prefix, for logging.</param>
    /// <returns>A ticket carrying a tenant, an application, and one scope.</returns>
    /// <remarks>
    /// There is no role claim. <see cref="KyberwareRoles.Rank"/> ranks an absent role below every
    /// requirement, so even if a configuration policy were misconfigured to accept this scheme, the
    /// role floor would still refuse it. Two independent reasons, because this is the credential that
    /// is assumed to be in the wrong hands.
    /// </remarks>
    private AuthenticateResult Success(SdkKeyCandidate candidate, string prefix)
    {
        Claim[] claims =
        [
            new(KyberwareClaimTypes.TenantId, candidate.TenantId.ToString()),
            new(KyberwareClaimTypes.TenantCreatedAt, candidate.TenantCreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            new(KyberwareClaimTypes.ActorId, candidate.KeyId.ToString()),
            new(KyberwareClaimTypes.ActorType, KyberwareCaller.SdkKeyActor),
            new(KyberwareClaimTypes.AppId, candidate.AppId.ToString()),
            new(KyberwareClaimTypes.KeyPrefix, prefix),
            new(KyberwareClaimTypes.Scope, KyberwareScopes.SdkIngest),
        ];

        ClaimsPrincipal principal = new(new ClaimsIdentity(claims, Scheme.Name));

        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
