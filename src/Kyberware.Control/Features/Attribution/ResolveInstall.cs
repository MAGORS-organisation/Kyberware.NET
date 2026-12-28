using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Domain.Attribution;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Persistence.Repositories;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// What <see cref="ResolveInstall"/> decided.
/// </summary>
/// <param name="Response">The answer to return, or <see langword="null"/> when the request failed
/// with a claim code problem instead.</param>
/// <param name="ClaimCodeError">Why a presented claim code could not be redeemed, which the endpoint
/// turns into an RFC 9457 document rather than a silent <c>none</c>.</param>
public sealed record ResolveOutcome(ResolveResponseDto? Response, ClaimCodeStatus? ClaimCodeError);

/// <summary>
/// <c>POST /v1/resolve</c> — hands a freshly installed application the context of the click that
/// led to it.
/// </summary>
/// <remarks>
/// <para>
/// The strategies run in the configured order and the first one that matches wins. The
/// order is configuration because it is a product decision: the default is the three deterministic
/// strategies, strongest first, and probabilistic matching is not in it.
/// </para>
/// <para>
/// Three properties are enforced here rather than hoped for.
/// </para>
/// <list type="number">
///   <item>
///     <description>
///     <b>Consent is an input, not a filter.</b> Cross-session linking of a click to an install is
///     what the <c>full</c> consent mode covers and what ePrivacy art. 5(3) puts behind documented
///     consent, so without it no click is looked up at all and the answer is <c>none</c> with the
///     reason recorded. A match that is stored already is not given out either, because the user can
///     have withdrawn the consent. Device signals go further still: the only code that can read them
///     is an instance method of <see cref="ProbabilisticConsent"/>, and without the grant no such
///     instance exists. Under the <c>off</c> consent mode not even the installation is stored.
///     </description>
///   </item>
///   <item>
///     <description>
///     <b>One install, one attribution.</b> A repeated call finds the stored decision and, when the
///     consent permits it, returns it unchanged; it never writes a second row. The single exception
///     is narrow and deliberate: a stored <c>none</c> may be replaced in place when the caller comes back with
///     deterministic evidence it did not have before, which is what makes "ask for a new claim
///     code" a real remedy.
///     </description>
///   </item>
///   <item>
///     <description>
///     <b>One click, one install.</b> The second installation to present the same click identifier
///     is told <c>none</c>. That is enforced by the partial unique index on
///     <c>attributions(click_id)</c>, whose verdict <see cref="AttributionRepository"/> translates —
///     not by a check in this class, which could lose a race.
///     </description>
///   </item>
/// </list>
/// <para>
/// Every decision, including every refusal, is written with an evidence document naming what
/// decided it. The reason is blunt: when a customer disputes an attribution, that document is
/// the only defence.
/// </para>
/// </remarks>
public sealed partial class ResolveInstall
{
    /// <summary>Confidence of a deterministic strategy. Never approximated.</summary>
    private const decimal DeterministicConfidence = 1.00m;

    /// <summary>
    /// How old a click is at most when the database gets it. The edge node writes the clicks in batches after the redirect
    /// (every 250 ms by default), so that no redirect waits for PostgreSQL.
    /// </summary>
    private static readonly TimeSpan ClickDelay = TimeSpan.FromSeconds(2);

    /// <summary>The time between two lookups of a click that is not stored yet.</summary>
    private static readonly TimeSpan ClickDelayStep = TimeSpan.FromMilliseconds(200);

    private readonly IAttributionStore _store;
    private readonly IClickLookup _clicks;
    private readonly IClickIdCodec _clickIds;
    private readonly ClaimCodeService _claimCodes;
    private readonly LoginKeyHasher _loginKeys;
    private readonly IIpHasher _ipHasher;
    private readonly AttributionMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly AttributionOptions _options;
    private readonly ILogger<ResolveInstall> _logger;
    private readonly ILoginHintStore? _loginHints;

    /// <summary>
    /// Creates the use case.
    /// </summary>
    /// <param name="store">Storage seam for installations, attributions, claim codes and links.</param>
    /// <param name="clicks">Click stream lookup, always with a bounded time window.</param>
    /// <param name="clickIds">Click identifier codec; recovers the embedded timestamp and detects tampering.</param>
    /// <param name="claimCodes">Claim code issuance and redemption.</param>
    /// <param name="loginKeys">Account hash used by login reconciliation.</param>
    /// <param name="ipHasher">Address truncation, used only under full consent.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="options">Attribution options.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="loginHints">Optional indexed <c>O(1)</c> login-hint store consulted before scanning raw click candidates.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public ResolveInstall(
        IAttributionStore store,
        IClickLookup clicks,
        IClickIdCodec clickIds,
        ClaimCodeService claimCodes,
        LoginKeyHasher loginKeys,
        IIpHasher ipHasher,
        AttributionMetrics metrics,
        TimeProvider timeProvider,
        IOptions<AttributionOptions> options,
        ILogger<ResolveInstall> logger,
        ILoginHintStore? loginHints = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clicks);
        ArgumentNullException.ThrowIfNull(clickIds);
        ArgumentNullException.ThrowIfNull(claimCodes);
        ArgumentNullException.ThrowIfNull(loginKeys);
        ArgumentNullException.ThrowIfNull(ipHasher);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _clicks = clicks;
        _clickIds = clickIds;
        _claimCodes = claimCodes;
        _loginKeys = loginKeys;
        _ipHasher = ipHasher;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
        _loginHints = loginHints;
    }

    /// <summary>
    /// Resolves one installation.
    /// </summary>
    /// <param name="request">The validated request body.</param>
    /// <param name="caller">The authenticated tenant and application.</param>
    /// <param name="remoteAddress">Address the call arrived from, used only to derive a truncated
    /// network prefix and only when consent allows. Never stored raw, never logged.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer, or a claim code failure for the endpoint to report.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public async Task<ResolveOutcome> ExecuteAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        IPAddress? remoteAddress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        Platform platform = ParsePlatform(request.Platform);

        ConsentSignal? signal = request.Consent is { } consent
            ? new ConsentSignal
            {
                Analytics = consent.Analytics,
                Attribution = consent.Attribution,
                Timestamp = consent.Ts,
                Source = "sdk",
            }
            : null;

        ConsentMode tenantMode = await _store.GetTenantConsentModeAsync(caller.TenantId, cancellationToken);
        ConsentDecision decision = ConsentGate.Evaluate(tenantMode, domainOverride: null, signal);
        ConsentContext context = new(caller.TenantId, tenantMode, signal);

        // `off` stores no identifier at all, so the installation is neither read nor written. The answer is the one
        // for a missing consent. It is not final, because the tenant can change the mode.
        if (decision.EffectiveMode == ConsentMode.Off)
        {
            _metrics.Rejected(AttributionMetrics.ConsentOffOutcome);

            return new ResolveOutcome(NoMatchResponse(ConsentRetryWindowSeconds()), ClaimCodeError: null);
        }

        IReadOnlyList<AttributionStrategy> order = _options.ResolveOrder();

        // The capability that gates every use of the device signals. Null here means the request's
        // signals object is dropped with the request: nothing below can read it, so nothing below
        // can store it.
        ProbabilisticConsent? grant = ProbabilisticConsent.TryGrant(_options, order, decision);

        byte[]? loginKeyHash = decision.AllowClickIdLinking && !string.IsNullOrWhiteSpace(request.LoginKey)
            ? _loginKeys.Hash(request.LoginKey)
            : null;

        string normalizedPlatform = PlatformName(platform);
        string? clippedAppVersion = ClippedText.Of(request.AppVersion, ClippedText.AppVersionLength);
        string? consentedReferrer = decision.AllowClickIdLinking
            ? ClippedText.Of(request.Referrer, InstallReferrerParser.MaxReferrerLength)
            : null;

        Install install = await _store.GetOrCreateInstallAsync(
            new Install
            {
                TenantId = caller.TenantId,
                AppId = caller.AppId,
                InstallId = request.InstallId,
                FirstOpenAt = now,
                Platform = normalizedPlatform,
                AppVersion = clippedAppVersion,

                // The referrer is kept verbatim so a disputed attribution can be re-examined
                // against the original evidence — but only when consent allows the linkage it
                // describes. Without that, it is a click identifier we have no basis to keep. The
                // domain of the clicked link can still forbid that linkage, and it is known only
                // after matching, so the referrer is written once the final decision is made.
                RawReferrer = null,
                LoginKeyHash = loginKeyHash,
                CreatedAt = now,
            },
            cancellationToken);

        await _store.BackfillInstallAsync(
            install.Id,
            normalizedPlatform,
            clippedAppVersion,
            rawReferrer: null,
            cancellationToken);

        if (loginKeyHash is not null && install.LoginKeyHash is null)
        {
            await _store.RecordLoginKeyAsync(install.Id, loginKeyHash, cancellationToken);
        }

        AttributionRecord? stored = await _store.FindAttributionByInstallAsync(install.Id, cancellationToken);

        // A decision already exists, so this call re-reads it instead of making a new one. The
        // referrer of this call is no evidence of that decision, and no domain check covers it, so
        // it is not stored.
        if (stored is not null && !string.Equals(stored.MatchType, MatchTypeNames.None, StringComparison.Ordinal))
        {
            return new ResolveOutcome(await RespondAsync(stored, context, cancellationToken), ClaimCodeError: null);
        }

        // Without attribution consent nothing is linked, but the answer is not final: the host
        // application may record consent later, and the deterministic evidence - the install
        // referrer above all - stays valid for the referrer window. The window travels as
        // expires_in, so an SDK re-asks once consent arrives instead of caching "none" forever.
        StrategyOutcome outcome = decision.AllowClickIdLinking
            ? await RunStrategiesAsync(request, caller, order, grant, install, now, remoteAddress, cancellationToken)
            : new StrategyOutcome(
                AttributionResult.NoMatch(AttributionReasons.ConsentMissing),
                MatchedClickId: null,
                WindowSeconds: ConsentRetryWindowSeconds(),
                ClaimCode: null,
                ClaimCodeError: null);

        if (outcome.ClaimCodeError is { } claimCodeError)
        {
            return new ResolveOutcome(Response: null, claimCodeError);
        }

        if (outcome.Result.Matched)
        {
            AttributedLink? matchedLink = outcome.Result.LinkId is long matchedLinkId
                ? await _store.FindLinkAsync(matchedLinkId, cancellationToken)
                : null;
            ConsentDecision domainConsent = await DecideForLinkAsync(matchedLink, context, cancellationToken);

            if (!domainConsent.AllowClickIdLinking)
            {
                decision = domainConsent;
                outcome = new StrategyOutcome(
                    AttributionResult.NoMatch(AttributionReasons.ConsentMissing),
                    MatchedClickId: null,
                    WindowSeconds: ConsentRetryWindowSeconds(),
                    ClaimCode: null,
                    ClaimCodeError: null);
            }
        }

        // The domain of the click in the referrer is known only when the referrer is the match. Any other referrer
        // can name a click too, because a routing rule can put the click identifier under any key.
        bool keepReferrer = decision.AllowClickIdLinking;
        if (keepReferrer && consentedReferrer is not null && outcome.Result.MatchType != MatchType.InstallReferrer)
        {
            keepReferrer = (await DecideForLinkAsync(link: null, context, cancellationToken)).AllowClickIdLinking;
        }

        await KeepReferrerAsync(install, keepReferrer ? consentedReferrer : null, cancellationToken);

        AttributionResult result = Enrich(outcome.Result, decision);

        return new ResolveOutcome(
            await PersistAsync(result, outcome, stored, install, caller, context, now, cancellationToken),
            ClaimCodeError: null);
    }

    /// <summary>
    /// Decides for the domain of one link, which can be stricter than the tenant. When the link is not found, because it
    /// is quarantined or deleted or because nothing names it, the strictest domain of the tenant decides.
    /// </summary>
    /// <param name="link">The link, or <see langword="null"/> when it is not known.</param>
    /// <param name="context">The consent of this request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task<ConsentDecision> DecideForLinkAsync(
        AttributedLink? link,
        ConsentContext context,
        CancellationToken cancellationToken)
    {
        ConsentMode? domainOverride = link is null
            ? await _store.GetStrictestDomainConsentModeAsync(context.TenantId, cancellationToken)
            : link.DomainConsentMode;

        return ConsentGate.Evaluate(context.TenantMode, domainOverride, context.Signal);
    }

    /// <summary>
    /// Stores the install referrer once the final consent decision allows the linkage it describes.
    /// </summary>
    /// <param name="install">The installation row.</param>
    /// <param name="referrer">The consented referrer, or <see langword="null"/> when the decision
    /// forbids keeping it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private Task KeepReferrerAsync(Install install, string? referrer, CancellationToken cancellationToken) =>
        referrer is null
            ? Task.CompletedTask
            : _store.BackfillInstallAsync(install.Id, platform: null, appVersion: null, referrer, cancellationToken);

    /// <summary>Runs the configured strategies in order and returns the first match.</summary>
    private async Task<StrategyOutcome> RunStrategiesAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        IReadOnlyList<AttributionStrategy> order,
        ProbabilisticConsent? grant,
        Install install,
        DateTimeOffset now,
        IPAddress? remoteAddress,
        CancellationToken cancellationToken)
    {
        var refusals = new AttributionEvidence();

        foreach (AttributionStrategy strategy in order)
        {
            StrategyOutcome attempt = strategy switch
            {
                AttributionStrategy.InstallReferrer =>
                    await TryInstallReferrerAsync(request, caller, now, cancellationToken),
                AttributionStrategy.Login =>
                    await TryLoginAsync(request, caller, now, cancellationToken),
                AttributionStrategy.ClaimCode =>
                    await TryClaimCodeAsync(request, caller, cancellationToken),
                AttributionStrategy.Probabilistic =>
                    await TryProbabilisticAsync(request, caller, install, grant, now, remoteAddress, cancellationToken),
                _ => Refused(strategy, AttributionReasons.NoStrategyMatched),
            };

            if (attempt.ClaimCodeError is not null)
            {
                return attempt;
            }

            if (attempt.Result.Matched)
            {
                return attempt;
            }

            RecordRefusal(refusals, strategy, attempt.Result);
        }

        AttributionResult none = AttributionResult.NoMatch(AttributionReasons.NoStrategyMatched);

        return new StrategyOutcome(
            none with { Evidence = Merge(none.Evidence, refusals.ToDictionary()) },
            MatchedClickId: null,
            WindowSeconds: null,
            ClaimCode: null,
            ClaimCodeError: null);
    }

    /// <summary>
    /// S1 — the Android Play Install Referrer.
    /// </summary>
    /// <remarks>
    /// The click identifier carries its own encrypted timestamp, so the lookup can bound
    /// <c>occurred_at</c> and the planner can prune the partitions of <c>click_events</c>. Without
    /// that bound the query touches every partition and its cost grows linearly with retention —
    /// a silent debt, which only becomes visible half a year after launch.
    /// </remarks>
    private async Task<StrategyOutcome> TryInstallReferrerAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        const AttributionStrategy strategy = AttributionStrategy.InstallReferrer;

        if (!InstallReferrerParser.TryGetClickId(request.Referrer, out string clickId))
        {
            // Not an error. An organic install has no dl_cid and the application simply continues
            // its normal onboarding.
            return Refused(strategy, AttributionReasons.NoClickId);
        }

        if (!_clickIds.TryDecode(clickId, out DateTimeOffset occurredAt, out _))
        {
            // The identifier is authenticated, so a failed decode is a mutated identifier rather
            // than an unlucky one. It is recorded as tampered and never matched.
            _metrics.Tampered(AttributionStrategyNames.InstallReferrer);
            LogTamperedClickId(_logger, caller.TenantId, clickId.Length);

            return new StrategyOutcome(
                AttributionResult.NoMatch(AttributionReasons.TamperedClickId) with
                {
                    Evidence = Merge(
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [AttributionEvidence.ReasonKey] = AttributionReasons.TamperedClickId,
                        },
                        new AttributionEvidence(strategy).With(AttributionEvidence.TamperedKey, "true").ToDictionary()),
                },
                MatchedClickId: null,
                WindowSeconds: null,
                ClaimCode: null,
                ClaimCodeError: null);
        }

        TimeSpan age = now - occurredAt;

        if (age > TimeSpan.FromDays(_options.MaxReferrerAgeDays))
        {
            return Refused(strategy, AttributionReasons.ReferrerTooOld);
        }

        TimeSpan half = TimeSpan.FromMinutes(_options.ClickWindowMinutes);
        ClickRecord? click = await _clicks.FindByClickIdAsync(clickId, occurredAt - half, occurredAt + half, cancellationToken);

        // A web page can ask for its match before the click is stored, and this answer is final. The identifier is
        // authenticated, so only a real click is waited for. The clock of the edge node can be ahead.
        for (TimeSpan waited = age > TimeSpan.Zero ? age : TimeSpan.Zero; click is null && waited < ClickDelay; waited += ClickDelayStep)
        {
            await Task.Delay(ClickDelayStep, _timeProvider, cancellationToken);
            click = await _clicks.FindByClickIdAsync(clickId, occurredAt - half, occurredAt + half, cancellationToken);
        }

        if (click is null)
        {
            return Refused(strategy, AttributionReasons.ClickNotFound);
        }

        if (click.TenantId != caller.TenantId)
        {
            // A click that belongs to somebody else is answered as "no match", never as a refusal:
            // a 403 would confirm the identifier exists.
            return Refused(strategy, AttributionReasons.ForeignTenant);
        }

        AttributionEvidence evidence = new AttributionEvidence(strategy)
            .With(AttributionEvidence.ClickOccurredAtKey, click.OccurredAt)
            .With(AttributionEvidence.ElapsedMinutesKey, (long)age.TotalMinutes);

        return Matched(
            MatchType.InstallReferrer,
            DeterministicConfidence,
            click,
            evidence,
            (int)TimeSpan.FromDays(_options.MaxReferrerAgeDays).TotalSeconds);
    }

    /// <summary>
    /// S2 — reconciliation of an anonymous web session with a signed-in account.
    /// </summary>
    /// <remarks>
    /// Matches against indexed login hints recorded via <c>POST /v1/login-hints</c> using the keyed
    /// account hash. The edge does not write account identifiers into <c>click_events.extra</c>, so
    /// no raw click-stream candidate scan is performed here.
    /// </remarks>
    private async Task<StrategyOutcome> TryLoginAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        const AttributionStrategy strategy = AttributionStrategy.Login;

        if (string.IsNullOrWhiteSpace(request.LoginKey) || request.LoginKey.Length > LoginKeyHasher.MaxLoginKeyLength)
        {
            return Refused(strategy, AttributionReasons.NoLoginKey);
        }

        byte[] hash = _loginKeys.Hash(request.LoginKey);
        TimeSpan window = TimeSpan.FromHours(_options.LoginWindowHours);

        if (_loginHints is not null)
        {
            ClickLoginHint? hint = await _loginHints.FindLatestAsync(
                caller.TenantId,
                hash,
                now - window,
                now,
                cancellationToken);

            if (hint is not null)
            {
                long? linkId = hint.LinkId;
                DateTimeOffset occurredAt = hint.OccurredAt;
                string? deeplinkPath = hint.DeeplinkPath;

                if (_clickIds.TryDecode(hint.ClickId, out DateTimeOffset clickAt, out _))
                {
                    ClickRecord? click = await _clicks.FindByClickIdAsync(
                        hint.ClickId,
                        clickAt.AddMinutes(-1),
                        clickAt.AddMinutes(1),
                        cancellationToken);

                    if (click is not null && click.TenantId != caller.TenantId)
                    {
                        return Refused(strategy, AttributionReasons.ForeignTenant);
                    }

                    // The click is often not stored yet when the hint comes, and the URL of the hint can name another
                    // link. The stored click knows its link, and the path of the hint belongs to the link of the hint.
                    if (click is not null)
                    {
                        deeplinkPath = !string.IsNullOrWhiteSpace(click.DeeplinkPath) ? click.DeeplinkPath
                            : click.LinkId == (hint.LinkId ?? click.LinkId) ? hint.DeeplinkPath
                            : null;
                        linkId = click.LinkId;
                        occurredAt = click.OccurredAt;
                    }
                }

                if (linkId is long resolvedLinkId)
                {
                    ClickRecord matchedClick = new()
                    {
                        Id = hint.Id,
                        OccurredAt = occurredAt,
                        TenantId = caller.TenantId,
                        LinkId = resolvedLinkId,
                        ClickId = hint.ClickId,
                        DeeplinkPath = deeplinkPath,
                    };

                    AttributionEvidence evidence = new AttributionEvidence(strategy)
                        .With(AttributionEvidence.ClickOccurredAtKey, occurredAt)
                        .With(AttributionEvidence.ElapsedMinutesKey, (long)(now - occurredAt).TotalMinutes)
                        .With(AttributionEvidence.CandidatesKey, 1);

                    return Matched(
                        MatchType.Login,
                        DeterministicConfidence,
                        matchedClick,
                        evidence,
                        (int)window.TotalSeconds);
                }
            }
        }

        return Refused(strategy, AttributionReasons.LoginNotFound);
    }

    /// <summary>
    /// S3 — the six characters the user read off the interstitial page.
    /// </summary>
    /// <remarks>
    /// A failure here does not fall through to the next strategy. The user deliberately typed a
    /// code, so an expired or unknown one is answered with a problem document that says so and
    /// says whether asking for a new code helps; quietly degrading to a probabilistic guess would
    /// be the wrong answer to a deterministic question.
    /// </remarks>
    private async Task<StrategyOutcome> TryClaimCodeAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        CancellationToken cancellationToken)
    {
        const AttributionStrategy strategy = AttributionStrategy.ClaimCode;

        if (string.IsNullOrWhiteSpace(request.ClaimCode))
        {
            return Refused(strategy, AttributionReasons.NoClaimCode);
        }

        ClaimCodeRedemption redemption = await _claimCodes.InspectAsync(request.ClaimCode, cancellationToken);

        if (redemption.Status != ClaimCodeStatus.Valid || redemption.Record is not { } record)
        {
            return new StrategyOutcome(
                AttributionResult.NoMatch(AttributionReasons.NoClaimCode),
                MatchedClickId: null,
                WindowSeconds: null,
                ClaimCode: null,
                redemption.Status);
        }

        if (record.TenantId != caller.TenantId)
        {
            return Refused(strategy, AttributionReasons.ForeignTenant);
        }

        // Inspected here, spent by the store in the transaction of the decision, so a database error
        // never burns a valid code. The partial unique index on attributions(click_id) guarantees at
        // most one winner.
        AttributionEvidence evidence = new AttributionEvidence(strategy)
            .With(AttributionEvidence.ClickOccurredAtKey, record.CreatedAt)
            .With(AttributionEvidence.WindowSecondsKey, (long)_options.ClaimCode.Ttl.TotalSeconds);

        long? linkId = record.LinkId;

        // Preserve any per-rule deeplink_path override recorded on the click event (ClaimCodeRecord
        // itself has no deeplink_path column).
        if (record.ClickId is { Length: > 0 } claimClickId
            && _clickIds.TryDecode(claimClickId, out DateTimeOffset clickAt, out _))
        {
            TimeSpan half = TimeSpan.FromMinutes(_options.ClickWindowMinutes);
            ClickRecord? click = await _clicks.FindByClickIdAsync(
                claimClickId,
                clickAt - half,
                clickAt + half,
                cancellationToken);

            if (click is not null && click.TenantId != caller.TenantId)
            {
                return Refused(strategy, AttributionReasons.ForeignTenant);
            }

            if (click is not null)
            {
                // The stored click knows its link. The server of a customer can leave the link out or name a wrong one.
                // The domain of the click would then not decide about the consent.
                linkId = click.LinkId;

                if (!string.IsNullOrWhiteSpace(click.DeeplinkPath))
                {
                    _ = evidence.With(ClickExtraKeys.DeeplinkPath, click.DeeplinkPath);
                }
            }
        }

        var result = new AttributionResult
        {
            Matched = true,
            MatchType = MatchType.ClaimCode,
            Confidence = DeterministicConfidence,
            ClickId = record.ClickId,
            LinkId = linkId,
            Evidence = evidence.ToDictionary(),
        };

        return new StrategyOutcome(
            result,
            record.ClickId,
            (int)_options.ClaimCode.Ttl.TotalSeconds,
            record,
            ClaimCodeError: null);
    }

    /// <summary>
    /// S4 — probabilistic matching. Off by default, consent gated, time bounded.
    /// </summary>
    /// <remarks>
    /// Past the window the answer is <c>none</c>, never a weak match. That is enforced twice: the
    /// candidate query only asks for clicks inside the window, and
    /// <see cref="ProbabilisticScorer"/> returns exactly zero once the elapsed time reaches it.
    /// The default window is sixty minutes rather than the seven days commercial vendors
    /// use, because beyond twenty-four hours a fingerprint match is more likely wrong than right.
    /// </remarks>
    private async Task<StrategyOutcome> TryProbabilisticAsync(
        ResolveRequestDto request,
        SdkCaller caller,
        Install install,
        ProbabilisticConsent? grant,
        DateTimeOffset now,
        IPAddress? remoteAddress,
        CancellationToken cancellationToken)
    {
        const AttributionStrategy strategy = AttributionStrategy.Probabilistic;

        if (grant is null)
        {
            // The module is off, is not in the configured order, or consent was not given. The
            // request's signals object was never read and is discarded with the request body.
            return Refused(strategy, AttributionReasons.ProbabilisticUnavailable);
        }

        string? ipPrefix = remoteAddress is null ? null : _ipHasher.Prefix(remoteAddress);
        DeviceSignals? signals = grant.Read(request.Signals, ipPrefix, request.OsVersion);

        if (signals is null)
        {
            return Refused(strategy, AttributionReasons.NoSignals);
        }

        IReadOnlyList<ClickRecord> candidates = await _clicks.FindCandidatesAsync(
            caller.TenantId,
            now - grant.Window,
            now,
            signals.IpPrefix,
            OsFamilyOf(install.Platform),
            cancellationToken);

        if (candidates.Count == 0)
        {
            return Refused(strategy, AttributionReasons.OutsideWindow);
        }

        ClickRecord? best = null;
        decimal bestScore = 0m;
        decimal runnerUp = 0m;

        foreach (ClickRecord candidate in candidates)
        {
            decimal score = ProbabilisticScorer.Score(
                signals,
                ToSignals(candidate),
                now - candidate.OccurredAt,
                grant.Window);

            if (score > bestScore)
            {
                runnerUp = bestScore;
                bestScore = score;
                best = candidate;
            }
            else if (score > runnerUp)
            {
                runnerUp = score;
            }
        }

        if (best is null || bestScore < grant.MinConfidence)
        {
            return Refused(
                strategy,
                bestScore <= 0m ? AttributionReasons.OutsideWindow : AttributionReasons.BelowMinConfidence,
                evidence => evidence
                    .With(AttributionEvidence.CandidatesKey, candidates.Count)
                    .With(AttributionEvidence.MinConfidenceKey, grant.MinConfidence));
        }

        DeviceSignals bestSignals = ToSignals(best);

        AttributionEvidence matchEvidence = new AttributionEvidence(strategy)
            .With(AttributionEvidence.ConsentKey, grant.ConsentReason)
            .With(AttributionEvidence.ClickOccurredAtKey, best.OccurredAt)
            .With(AttributionEvidence.ElapsedMinutesKey, (long)(now - best.OccurredAt).TotalMinutes)
            .With(AttributionEvidence.WindowSecondsKey, (long)grant.Window.TotalSeconds)
            .With(AttributionEvidence.CandidatesKey, candidates.Count)
            .With(AttributionEvidence.MinConfidenceKey, grant.MinConfidence)
            .With(AttributionEvidence.RunnerUpKey, runnerUp);

        DescribeSignals(matchEvidence, signals, bestSignals);

        return Matched(
            MatchType.Probabilistic,
            bestScore,
            best,
            matchEvidence,
            (int)grant.Window.TotalSeconds);
    }

    /// <summary>
    /// Writes the decision, honouring both uniqueness rules, and announces a new match.
    /// </summary>
    private async Task<ResolveResponseDto> PersistAsync(
        AttributionResult result,
        StrategyOutcome outcome,
        AttributionRecord? stored,
        Install install,
        SdkCaller caller,
        ConsentContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        AttributionRecord record = ToRecord(result, outcome, install, caller, now);

        if (stored is not null)
        {
            // The installation already carries a "none". Only strictly new deterministic evidence
            // may replace it, and it replaces the same row rather than adding one.
            if (!result.Matched || result.MatchType == MatchType.Probabilistic)
            {
                return await RespondAsync(stored, context, cancellationToken);
            }

            record.Evidence = MergeEvidenceJson(record.Evidence, AttributionEvidence.UpgradedFromKey, MatchTypeNames.None);

            AttributionCommitResult upgradeCommit = await _store.TryUpgradeNoneAttributionAtomicAsync(
                record,
                outcome.ClaimCode,
                WebhookEvents.AttributionCreated,
                now,
                upgraded => WebhookEvents.Render(upgraded, install.InstallId, caller.AppId),
                cancellationToken);

            CountRedemption(outcome, upgradeCommit);

            AttributionWriteResult upgrade = upgradeCommit.Write;

            if (upgrade.Outcome != AttributionOutcome.Created || upgrade.Record is null)
            {
                // The click or the code is gone. When the same call, sent twice, is what took it, the
                // installation has its match by now, so the answer is read again and not assumed.
                AttributionRecord? current = upgrade.Record
                    ?? await _store.FindAttributionByInstallAsync(install.Id, cancellationToken);

                return await RespondAsync(current ?? stored, context, cancellationToken);
            }

            // attribution.created was written to the outbox inside the upgrade transaction.
            _metrics.Decision(upgrade.Record.MatchType, upgrade.Record.Confidence);

            return await RespondAsync(upgrade.Record, context, cancellationToken);
        }

        AttributionCommitResult createCommit = await _store.TryCreateAttributionAtomicAsync(
            record,
            result.Matched ? LostClaim(record) : null,
            result.Matched ? outcome.ClaimCode : null,
            WebhookEvents.AttributionCreated,
            now,
            result.Matched ? created => WebhookEvents.Render(created, install.InstallId, caller.AppId) : null,
            cancellationToken);

        CountRedemption(outcome, createCommit);

        AttributionWriteResult write = createCommit.Write;

        switch (write.Outcome)
        {
            case AttributionOutcome.Created when write.Record is not null:
                // A match wrote attribution.created to the outbox inside the create transaction.
                _metrics.Decision(write.Record.MatchType, write.Record.Confidence);

                return await RespondAsync(write.Record, context, cancellationToken);

            case AttributionOutcome.AlreadyAttributed when write.Record is not null:
                // Another call for the same installation won the race, and its decision stands. The consent of this
                // call still decides whether the answer can have the match.
                return await RespondAsync(write.Record, context, cancellationToken);

            case AttributionOutcome.ClickAlreadyClaimed:
                // One click is worth one install, and the first one wins. The loser is told
                // "none", and the store recorded the refusal in the create transaction.
                _metrics.Decision(MatchTypeNames.None, 0m);

                return NoMatchResponse();

            case AttributionOutcome.Created:
            case AttributionOutcome.AlreadyAttributed:
            default:
                // No row came back with an outcome that promises one. Fail closed: report the
                // install as organic rather than inventing a match.
                LogWriteWithoutRecord(_logger, write.Outcome.ToString());
                return NoMatchResponse();
        }
    }

    /// <summary>
    /// Counts the claim code a decision was made from: redeemed when the decision spent it, consumed
    /// when a concurrent redemption had spent it first.
    /// </summary>
    private void CountRedemption(StrategyOutcome outcome, AttributionCommitResult commit)
    {
        if (outcome.ClaimCode is not null)
        {
            _metrics.ClaimCode(commit.ClaimCodeConsumed ? "redeemed" : "consumed");
        }
    }

    /// <summary>
    /// Builds the "none" that a losing double claim earns. It names the click identifier it wanted in
    /// the evidence document rather than in the indexed column.
    /// </summary>
    private static AttributionRecord LostClaim(AttributionRecord attempted)
    {
        var evidence = new AttributionEvidence()
            .With(AttributionEvidence.ReasonKey, AttributionReasons.ClickAlreadyClaimed)
            .With(AttributionEvidence.StrategyKey, attempted.MatchType);

        if (attempted.ClickId is { Length: > 0 } refused)
        {
            evidence.With("refused_click_id", refused);
        }

        return new AttributionRecord
        {
            TenantId = attempted.TenantId,
            InstallId = attempted.InstallId,

            // Null, and it has to be: the partial unique index on attributions(click_id) is what
            // refused the attempted row, so recording the identifier here would refuse it again.
            ClickId = null,
            LinkId = null,
            MatchType = MatchTypeNames.None,
            Confidence = 0m,
            MatchedAt = attempted.MatchedAt,
            Evidence = AttributionEvidence.ToJson(evidence.ToDictionary()),
        };
    }

    /// <summary>
    /// Turns a stored decision into the response body. Each answer with a match comes from here, and only when this
    /// request permits a new match too. A stored one can be older than a withdrawal or than a stricter consent mode, and a
    /// call with the consent can have made it a moment ago. It stays stored until the erasure, and the answer is not final,
    /// because the user can agree again.
    /// </summary>
    private async Task<ResolveResponseDto> RespondAsync(
        AttributionRecord record,
        ConsentContext context,
        CancellationToken cancellationToken)
    {
        MatchType matchType = MatchTypeNames.Parse(record.MatchType);

        if (matchType == MatchType.None)
        {
            return NoMatchResponse(RemainingWindowSeconds(record, _timeProvider.GetUtcNow()));
        }

        AttributedLink? link = record.LinkId is { } linkId
            ? await _store.FindLinkAsync(linkId, cancellationToken)
            : null;

        if (!(await DecideForLinkAsync(link, context, cancellationToken)).AllowClickIdLinking)
        {
            return NoMatchResponse(ConsentRetryWindowSeconds());
        }

        return new ResolveResponseDto
        {
            Matched = true,
            MatchType = record.MatchType,
            Confidence = record.Confidence,
            ClickId = record.ClickId,
            Link = link is null
                ? null
                : new ResolveLinkDto
                {
                    Id = link.Id.ToString(CultureInfo.InvariantCulture),
                    DeeplinkPath = DeeplinkPathOf(record, link),
                    Campaign = link.Campaign,
                    Title = link.Title,
                },

            // Parameters come from the link, never from the referrer the client presented. A value
            // the caller supplied must not come back as engine output, and using only stored data
            // is also what makes a repeated call return byte-identical parameters.
            Params = link?.Parameters ?? ReadOnlyDictionary<string, string>.Empty,
            ExpiresIn = 0,
        };
    }

    /// <summary>The answer for an install nothing matched: organic, and not an error.</summary>
    private static ResolveResponseDto NoMatchResponse(int expiresIn = 0) => new()
    {
        Matched = false,
        MatchType = MatchTypeNames.None,
        Confidence = 0m,
        ExpiresIn = expiresIn,
    };

    /// <summary>
    /// How long a no-match answer given for want of consent may still change: the install
    /// referrer window, after which the deterministic evidence is gone anyway.
    /// </summary>
    private int ConsentRetryWindowSeconds() =>
        (int)Math.Min(int.MaxValue, TimeSpan.FromDays(_options.MaxReferrerAgeDays).TotalSeconds);

    /// <summary>
    /// What is left of a stored no-match answer's window, so a repeat call gets the same
    /// deadline rather than a fresh one. Zero - final - when the record carries no window.
    /// </summary>
    private static int RemainingWindowSeconds(AttributionRecord record, DateTimeOffset now)
    {
        if (record.WindowSeconds is not int window || window <= 0)
        {
            return 0;
        }

        double elapsed = (now - record.MatchedAt).TotalSeconds;
        return (int)Math.Clamp(window - elapsed, 0, int.MaxValue);
    }

    /// <summary>Builds the row for a decision.</summary>
    private static AttributionRecord ToRecord(
        AttributionResult result,
        StrategyOutcome outcome,
        Install install,
        SdkCaller caller,
        DateTimeOffset now) => new()
        {
            TenantId = caller.TenantId,
            InstallId = install.Id,
            ClickId = result.Matched ? result.ClickId : null,
            LinkId = result.Matched ? result.LinkId : null,
            MatchType = MatchTypeNames.From(result.MatchType),
            Confidence = result.Confidence,
            MatchedAt = now,
            WindowSeconds = outcome.WindowSeconds,
            Evidence = AttributionEvidence.ToJson(result.Evidence),
        };

    /// <summary>Adds the consent reason to whatever the strategy recorded.</summary>
    private static AttributionResult Enrich(AttributionResult result, ConsentDecision decision)
    {
        var evidence = new Dictionary<string, string>(result.Evidence, StringComparer.Ordinal)
        {
            [AttributionEvidence.ConsentKey] = decision.Reason,
        };

        return result with { Evidence = new ReadOnlyDictionary<string, string>(evidence) };
    }

    /// <summary>Builds the outcome of a matching strategy.</summary>
    private static StrategyOutcome Matched(
        MatchType matchType,
        decimal confidence,
        ClickRecord click,
        AttributionEvidence evidence,
        int? windowSeconds)
    {
        if (!string.IsNullOrWhiteSpace(click.DeeplinkPath))
        {
            evidence.With(ClickExtraKeys.DeeplinkPath, click.DeeplinkPath);
        }

        var result = new AttributionResult
        {
            Matched = true,
            MatchType = matchType,
            Confidence = confidence,
            ClickId = click.ClickId,
            LinkId = click.LinkId,
            DeeplinkPath = click.DeeplinkPath,
            Evidence = evidence.ToDictionary(),
        };

        return new StrategyOutcome(result, click.ClickId, windowSeconds, ClaimCode: null, ClaimCodeError: null);
    }

    /// <summary>Builds the outcome of a strategy that did not match.</summary>
    private static StrategyOutcome Refused(
        AttributionStrategy strategy,
        string reason,
        Action<AttributionEvidence>? describe = null)
    {
        var evidence = new AttributionEvidence(strategy).With(AttributionEvidence.ReasonKey, reason);
        describe?.Invoke(evidence);

        AttributionResult result = AttributionResult.NoMatch(reason);

        return new StrategyOutcome(
            result with { Evidence = Merge(result.Evidence, evidence.ToDictionary()) },
            MatchedClickId: null,
            WindowSeconds: null,
            ClaimCode: null,
            ClaimCodeError: null);
    }

    /// <summary>Folds one strategy's refusal into the combined evidence of a "none".</summary>
    private static void RecordRefusal(AttributionEvidence combined, AttributionStrategy strategy, AttributionResult result)
    {
        string reason = result.Evidence.TryGetValue(AttributionEvidence.ReasonKey, out string? value)
            ? value
            : AttributionReasons.NoStrategyMatched;

        combined.With(AttributionEvidence.SignalKeyPrefix.Length > 0 ? StrategyReasonKey(strategy) : reason, reason);

        if (result.Evidence.TryGetValue(AttributionEvidence.TamperedKey, out string? tampered))
        {
            combined.With(AttributionEvidence.TamperedKey, tampered);
        }
    }

    /// <summary>Evidence key under which one strategy's refusal is recorded.</summary>
    private static string StrategyReasonKey(AttributionStrategy strategy) => strategy switch
    {
        AttributionStrategy.InstallReferrer => "refused." + AttributionStrategyNames.InstallReferrer,
        AttributionStrategy.Login => "refused." + AttributionStrategyNames.Login,
        AttributionStrategy.ClaimCode => "refused." + AttributionStrategyNames.ClaimCode,
        AttributionStrategy.Probabilistic => "refused." + AttributionStrategyNames.Probabilistic,
        _ => "refused.unknown",
    };

    /// <summary>Names the signals that agreed, with the weight each contributed.</summary>
    private static void DescribeSignals(AttributionEvidence evidence, DeviceSignals candidate, DeviceSignals click)
    {
        if (Same(candidate.IpPrefix, click.IpPrefix))
        {
            evidence.ProbabilisticSignal("ip_prefix", ProbabilisticScorer.IpPrefixWeight);
        }

        if (Same(candidate.OsVersion, click.OsVersion))
        {
            evidence.ProbabilisticSignal("os_version", ProbabilisticScorer.OsVersionWeight);
        }

        if (Same(candidate.Language, click.Language))
        {
            evidence.ProbabilisticSignal("language", ProbabilisticScorer.LanguageWeight);
        }

        if (candidate.TimezoneOffsetMinutes is { } left && click.TimezoneOffsetMinutes is { } right && left == right)
        {
            evidence.ProbabilisticSignal("timezone", ProbabilisticScorer.TimezoneWeight);
        }

        if (Same(candidate.Screen, click.Screen))
        {
            evidence.ProbabilisticSignal("screen", ProbabilisticScorer.ScreenWeight);
        }
    }

    /// <summary>Reads the signals recorded with a click.</summary>
    /// <remarks>
    /// These values were written only under full consent, so an absent value is the normal case
    /// rather than a fault. Reading them here does not need the capability that reading the
    /// request's signals needs: they are already stored, and the decision to store them was taken
    /// at click time by the edge's own consent gate.
    /// </remarks>
    private static DeviceSignals ToSignals(ClickRecord click)
    {
        string? screen = null;
        int? timezone = null;

        if (click.Extra is { } extra)
        {
            if (extra.TryGetValue(ClickExtraKeys.Screen, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                screen = value;
            }

            if (extra.TryGetValue(ClickExtraKeys.TimezoneOffsetMinutes, out string? offset) &&
                int.TryParse(offset, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                timezone = parsed;
            }
        }

        return new DeviceSignals
        {
            Language = click.Language,
            Screen = screen,
            TimezoneOffsetMinutes = timezone,
            OsVersion = click.OsVersion,
            IpPrefix = click.IpPrefix,
        };
    }

    /// <summary>Prefers the path resolved for the click, falling back to the link's own.</summary>
    private static string? DeeplinkPathOf(AttributionRecord record, AttributedLink link)
    {
        if (!string.IsNullOrWhiteSpace(record.Evidence))
        {
            try
            {
                Dictionary<string, string>? evidence = JsonSerializer.Deserialize(
                    record.Evidence,
                    KyberwareDomainJsonContext.Default.DictionaryStringString);

                if (evidence is not null &&
                    evidence.TryGetValue(ClickExtraKeys.DeeplinkPath, out string? rulePath) &&
                    !string.IsNullOrWhiteSpace(rulePath))
                {
                    return rulePath;
                }
            }
            catch (JsonException)
            {
                // Fall back to link's own deeplink path
            }
        }

        return link.DeeplinkPath;
    }

    private static bool Same(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static ReadOnlyDictionary<string, string> Merge(
        IReadOnlyDictionary<string, string> first,
        IReadOnlyDictionary<string, string> second)
    {
        var merged = new Dictionary<string, string>(first, StringComparer.Ordinal);

        foreach (KeyValuePair<string, string> entry in second)
        {
            merged[entry.Key] = entry.Value;
        }

        return new ReadOnlyDictionary<string, string>(merged);
    }

    private static string MergeEvidenceJson(string evidenceJson, string key, string value)
    {
        Dictionary<string, string>? values = null;

        try
        {
            values = JsonSerializer.Deserialize(evidenceJson, KyberwareDomainJsonContext.Default.DictionaryStringString);
        }
        catch (JsonException)
        {
            // Explicit default: unreadable evidence is replaced rather than lost silently, and the
            // replacement still names why the row changed.
            values = null;
        }

        values ??= new Dictionary<string, string>(StringComparer.Ordinal);
        values[key] = value;

        return JsonSerializer.Serialize(values, KyberwareDomainJsonContext.Default.DictionaryStringString);
    }

    /// <summary>Maps the platform string of a request onto the domain enumeration, failing closed.</summary>
    private static Platform ParsePlatform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Platform.Unknown;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "ios" => Platform.Ios,
            "android" => Platform.Android,
            "desktop" => Platform.Desktop,
            "other" => Platform.Other,
            _ => Platform.Unknown,
        };
    }

    /// <summary>Stored spelling of a platform.</summary>
    private static string PlatformName(Platform platform) => platform switch
    {
        Platform.Ios => "ios",
        Platform.Android => "android",
        Platform.Desktop => "desktop",
        Platform.Other => "other",
        _ => "unknown",
    };

    /// <summary>Operating system family used to narrow the probabilistic candidate query.</summary>
    private static string? OsFamilyOf(string platform) => platform switch
    {
        "ios" => "iOS",
        "android" => "Android",
        _ => null,
    };

    /// <summary>What the consent decision of one request depends on, before a link and its domain are known.</summary>
    /// <param name="TenantId">The tenant of the caller.</param>
    /// <param name="TenantMode">The consent mode of the tenant.</param>
    /// <param name="Signal">The consent of the user, or <see langword="null"/> when the request has none.</param>
    private sealed record ConsentContext(Guid TenantId, ConsentMode TenantMode, ConsentSignal? Signal);

    /// <summary>The result of one strategy, plus what the persistence step needs from it.</summary>
    /// <param name="Result">The decision.</param>
    /// <param name="MatchedClickId">Click the strategy matched, when it matched one.</param>
    /// <param name="WindowSeconds">Width of the window that was in force, for the stored row.</param>
    /// <param name="ClaimCode">Claim code to spend once the write has been attempted.</param>
    /// <param name="ClaimCodeError">Why a presented claim code could not be used.</param>
    private sealed record StrategyOutcome(
        AttributionResult Result,
        string? MatchedClickId,
        int? WindowSeconds,
        ClaimCodeRecord? ClaimCode,
        ClaimCodeStatus? ClaimCodeError);

    [LoggerMessage(
        EventId = 5301,
        Level = LogLevel.Warning,
        Message = "A click identifier presented by tenant {TenantId} failed its integrity check and was recorded as tampered ({Length} characters).")]
    private static partial void LogTamperedClickId(ILogger logger, Guid tenantId, int length);

    [LoggerMessage(
        EventId = 5302,
        Level = LogLevel.Error,
        Message = "The attribution store reported outcome {Outcome} without returning a row; the install was reported as organic.")]
    private static partial void LogWriteWithoutRecord(ILogger logger, string outcome);
}

/// <summary>Webhook event types this module produces.</summary>
public static class WebhookEvents
{
    /// <summary>An installation was attributed to a click.</summary>
    public const string AttributionCreated = "attribution.created";

    /// <summary>Renders the payload of <see cref="AttributionCreated"/>, for a match of an installation and for a direct open.</summary>
    /// <param name="record">The stored attribution. It has a match.</param>
    /// <param name="installId">The identifier that the SDK made for the installation.</param>
    /// <param name="appId">The application of the installation.</param>
    /// <returns>The payload as the receivers get it.</returns>
    internal static string Render(AttributionRecord record, string installId, Guid appId)
    {
        Dictionary<string, string> data = new(StringComparer.Ordinal)
        {
            ["install_id"] = installId,
            ["app_id"] = appId.ToString(),
            ["match_type"] = record.MatchType,
            ["confidence"] = record.Confidence.ToString("0.00", CultureInfo.InvariantCulture),
        };

        if (record.ClickId is { Length: > 0 } clickId)
        {
            data["click_id"] = clickId;
        }

        if (record.LinkId is { } linkId)
        {
            data["link_id"] = linkId.ToString(CultureInfo.InvariantCulture);
        }

        WebhookPayload payload = new()
        {
            Event = AttributionCreated,
            Id = record.Id.ToString(),
            OccurredAt = record.MatchedAt,
            Data = new ReadOnlyDictionary<string, string>(data),
        };

        return JsonSerializer.Serialize(payload, AttributionJsonContext.Default.WebhookPayload);
    }
}
