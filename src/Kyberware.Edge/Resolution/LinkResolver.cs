using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;

using Kyberware.Crypto;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.RateLimiting;
using Kyberware.Edge.Rendering;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Kyberware.Edge.Resolution;

/// <summary>
/// The resolve pipeline: normalize, look up, classify, gate on consent, evaluate the rules,
/// mint a click identifier, record the click without blocking, respond.
/// </summary>
/// <remarks>
/// <para>
/// The order is not decoration. Consent is evaluated <em>before</em> routing because it is an input to
/// the decision — it decides whether a click identifier may be attached to the outgoing URL at all —
/// and not a filter applied to a finished answer. The click identifier is
/// minted before the event is written because the event carries it, and the event is written before
/// the response is returned because the response must never wait on telemetry.
/// </para>
/// <para>
/// The internal latency budget is 5.5 ms at the median against an 8 ms target, which dictates the
/// I/O shape: exactly one cache lookup, falling through to exactly one indexed query on a miss, and
/// nothing else on the path that produces a redirect. The three outcomes that
/// produce an HTML document take a second, separately cached read for the domain's branding; they are
/// already an order of magnitude more expensive to render and they are a small minority of traffic.
/// </para>
/// <para>
/// Every path that answers 404 does the same work in the same order — classify, gate, mint, record —
/// and returns the same bytes. That is the enumeration defence: a slug that never
/// existed, a slug whose link lives on another host and a slug whose link is not active are
/// indistinguishable to the client, so a scan learns nothing from either the body or the clock. On a
/// cache miss all of them also perform the same second cache write, so the expensive path is uniform
/// too. The single exception is a client already in the enumeration shadow ban, answered
/// before any lookup at all — by then its address, or its network, has proved that it is scanning this
/// host, and the ban exists for exactly that.
/// </para>
/// </remarks>
public sealed class LinkResolver
{
    /// <summary>Audience for single-use interstitial deferred-consent form tokens.</summary>
    internal const string ConsentTokenAudience = "kyberware:interstitial-consent";

    private const string ConsentHostClaim = "host";
    private const string ConsentSlugClaim = "slug";
    private const string ConsentFormType = "application/x-www-form-urlencoded";

    /// <summary>
    /// The form of the interstitial has one field with a token of some hundred characters, also with the longest host.
    /// </summary>
    private const int MaxConsentFormBytes = 8192;
    private const int MaxConsentFormFields = 8;
    private const int MaxConsentFieldName = 64;
    private const int MaxConsentFieldValue = 4096;

    /// <summary>How long the form can need until it is complete. A browser sends it together with the headers.</summary>
    private static readonly TimeSpan LongestConsentForm = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How many claim codes one interstitial may draw before it is served without one.
    /// </summary>
    /// <remarks>
    /// Each draw is a round trip on the resolve path, so the bound is small. It does not have to be large:
    /// even with ten million live codes in one tenant a draw collides about three times in a hundred, and
    /// three in a row about three times in a hundred thousand.
    /// </remarks>
    private const int MaxClaimCodeDraws = 3;

    private static readonly TimeSpan ConsentTokenLifetime = TimeSpan.FromMinutes(10);

    private readonly HybridCache _cache;
    private readonly ILinkStore _links;
    private readonly IDomainConfigStore _domains;
    private readonly IClientClassifier _classifier;
    private readonly IBotVerifier _botVerifier;
    private readonly IRoutingEngine _routing;
    private readonly IClickEventSink _sink;
    private readonly IClickIdCodec _clickIds;
    private readonly IIpHasher _ipHasher;
    private readonly NotFoundEnumerationGuard _guard;
    private readonly EdgeMetrics _metrics;
    private readonly EdgeCacheOptions _cacheOptions;
    private readonly EdgeOptions _options;
    private readonly EdgePrivacyOptions _privacy;
    private readonly InterstitialOptions _interstitial;
    private readonly EdgeClaimCodeOptions _claimCodeOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LinkResolver> _logger;
    private readonly ClaimCodeGenerator? _claimCodes;
    private readonly IClaimCodeWriter? _claimCodeWriter;
    private readonly SignedTokenCodec? _tokenCodec;

    /// <summary>Creates the pipeline.</summary>
    /// <param name="cache">The two-level link cache.</param>
    /// <param name="links">The link store behind the cache.</param>
    /// <param name="domains">Per-host runtime configuration, read only for HTML responses.</param>
    /// <param name="classifier">Client classifier.</param>
    /// <param name="botVerifier">Crawler confirmation.</param>
    /// <param name="routing">Rule evaluator.</param>
    /// <param name="sink">Bounded, non-blocking click event sink.</param>
    /// <param name="clickIds">Click identifier codec.</param>
    /// <param name="ipHasher">Address hasher; supplies both the click stream fields and the limiter key.</param>
    /// <param name="guard">Anti-enumeration budget.</param>
    /// <param name="metrics">Edge instruments.</param>
    /// <param name="cacheOptions">Cache expiry policy.</param>
    /// <param name="options">Edge options; supply the preview switch.</param>
    /// <param name="privacy">Deployment-wide ceiling on the hash and the network prefix of an address.</param>
    /// <param name="interstitial">Page options; supply whether a claim code would be shown at all.</param>
    /// <param name="claimCodeOptions">Whether the interstitial issues claim codes, and for how long they live.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="claimCodes">Generator for deterministic iOS claim codes.</param>
    /// <param name="claimCodeWriter">Storage writer for issued claim codes.</param>
    /// <param name="tokenCodec">Optional signed token codec used for zero-JS deferred consent forms.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public LinkResolver(
        HybridCache cache,
        ILinkStore links,
        IDomainConfigStore domains,
        IClientClassifier classifier,
        IBotVerifier botVerifier,
        IRoutingEngine routing,
        IClickEventSink sink,
        IClickIdCodec clickIds,
        IIpHasher ipHasher,
        NotFoundEnumerationGuard guard,
        EdgeMetrics metrics,
        EdgeCacheOptions cacheOptions,
        IOptions<EdgeOptions> options,
        IOptions<EdgePrivacyOptions> privacy,
        IOptions<InterstitialOptions> interstitial,
        IOptions<EdgeClaimCodeOptions> claimCodeOptions,
        TimeProvider timeProvider,
        ILogger<LinkResolver> logger,
        ClaimCodeGenerator? claimCodes = null,
        IClaimCodeWriter? claimCodeWriter = null,
        SignedTokenCodec? tokenCodec = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(botVerifier);
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(clickIds);
        ArgumentNullException.ThrowIfNull(ipHasher);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(cacheOptions);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(privacy);
        ArgumentNullException.ThrowIfNull(interstitial);
        ArgumentNullException.ThrowIfNull(claimCodeOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _cache = cache;
        _links = links;
        _domains = domains;
        _classifier = classifier;
        _botVerifier = botVerifier;
        _routing = routing;
        _sink = sink;
        _clickIds = clickIds;
        _ipHasher = ipHasher;
        _guard = guard;
        _metrics = metrics;
        _cacheOptions = cacheOptions;
        _options = options.Value;
        _privacy = privacy.Value;
        _interstitial = interstitial.Value;
        _claimCodeOptions = claimCodeOptions.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _claimCodes = claimCodes;
        _claimCodeWriter = claimCodeWriter;
        _tokenCodec = tokenCodec;
    }

    /// <summary>
    /// Resolves one request.
    /// </summary>
    /// <param name="context">The incoming request.</param>
    /// <param name="rawSlug">The single path segment, exactly as routed.</param>
    /// <param name="cancellationToken">Cancellation for the cache and database reads.</param>
    /// <returns>The response.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public async Task<IResult> ResolveAsync(HttpContext context, string rawSlug, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long started = Stopwatch.GetTimestamp();

        using Activity? span = EdgeActivitySource.StartResolve();

        DateTimeOffset now = _timeProvider.GetUtcNow();
        IPAddress? remoteIp = ClientRequestFactory.Canonical(context.Connection.RemoteIpAddress);
        string networkKey = EdgeRateLimitPartitions.NetworkKey(_ipHasher, remoteIp);

        if (!NotFoundEnumerationGuard.TryReadSource(context, networkKey, out NotFoundSource source))
        {
            // The request never named anything addressable, so there is no budget to charge and no
            // click to record.
            EdgeLog.NotServed(_logger, "-", NotFoundReasons.UnusableHost);
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return InterstitialResults.NotFound();
        }

        string host = source.Host;

        // The only short circuit in the pipeline, and a deliberate one: a shadow banned client is
        // answered without a cache read or a query, and sees the same document as every other miss.
        if (await _guard.IsShadowBannedAsync(context, source, cancellationToken))
        {
            EdgeLog.NotServed(_logger, host, NotFoundReasons.ShadowBanned);
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return InterstitialResults.NotFound();
        }

        // A slug carrying homoglyphs or characters outside the alphabet cannot name a link, so
        // it is answered like any other miss rather than being handed to the store.
        bool slugUsable = SlugPolicy.TryNormalize(rawSlug, out string slug) && !SlugPolicy.IsReserved(slug);

        LinkSnapshot? link = null;
        bool factoryRan = false;

        if (slugUsable)
        {
            using Activity? lookupSpan = EdgeActivitySource.StartLookup();

            LookupResult result = await LookupAsync(host, slug, cancellationToken);

            if (result.Failed)
            {
                Record(started, ResolveOutcomes.Unavailable, CacheLevels.Miss, ClientContext.Empty, DecisionNames.NotFound);
                return DependencyUnavailable();
            }

            link = result.Link;
            factoryRan = result.FactoryRan;
        }

        string cacheLevel = !slugUsable ? CacheLevels.None : factoryRan ? CacheLevels.Miss : CacheLevels.Local;

        ClientContext client = await ClassifyAsync(context, host, now, networkKey, cancellationToken);

        ConsentSignal? signal = ConsentSignalReader.Read(context.Request, now);

        // Without a link there is no tenant, and nobody whose consent mode allows data about the visitor.
        ConsentDecision consent = ConsentGate.Evaluate(
            link?.TenantConsentMode ?? ConsentMode.Off,
            link?.DomainConsentMode,
            signal);

        string clickId = _clickIds.New(now);

        LinkServeState state = link is null ? LinkServeState.NotFound : link.GetServeState(now);

        RoutingDecision decision;

        using (Activity? routeSpan = EdgeActivitySource.StartRoute())
        {
            decision = state == LinkServeState.Servable && link is not null
                ? _routing.Evaluate(link.RoutingRules, client, consent, clickId)
                : ServeStateDecision(state);
        }

        ResolveOutcome outcome;

        using (Activity? renderSpan = EdgeActivitySource.StartRender())
        {
            outcome = await RespondAsync(
                context, host, slug, slugUsable, link, state, decision, client, consent, signal is not null, clickId, cancellationToken);

            // Only a slug that names nothing is a probe. A real link that has expired, is scheduled or
            // is switched off answers with the same 404, but the people following it are its audience,
            // not a scanner: charging them would shadow ban everybody behind the address of an office or of
            // a mobile network, for all links of the host, on the day a campaign ends.
            if (link is null)
            {
                outcome = await ChargeNotFoundBudgetAsync(outcome, source, cancellationToken);
            }
        }

        double elapsedSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

        // Preview runs the whole pipeline and records nothing, so a rule can be debugged
        // against production data without moving a campaign's numbers. A HEAD is the same kind of
        // request: nobody followed the link, a mail gateway or a chat client checked that it exists.
        if (!IsProbe(context.Request))
        {
            WriteClickEvent(link, client, consent, decision, outcome.DecisionName, clickId, now, networkKey, remoteIp, elapsedSeconds);
        }

        if (string.Equals(outcome.Metric, ResolveOutcomes.Redirect, StringComparison.Ordinal))
        {
            // The Location carries this visitor's click identifier and was chosen for this visitor's
            // device. A shared cache in front of the edge that kept the answer would hand both to
            // everybody else: a redirect is never cached.
            context.Response.Headers.CacheControl = "no-store";
        }

        if (outcome.Reason is { } reason)
        {
            EdgeLog.NotServed(_logger, host, reason);
        }
        else
        {
            EdgeLog.Resolved(_logger, host, slugUsable ? slug : "-", outcome.DecisionName, cacheLevel, elapsedSeconds * 1000d);
        }

        _metrics.RecordResolve(
            elapsedSeconds,
            outcome.Metric,
            cacheLevel,
            ChannelNames.From(client.Channel),
            outcome.DecisionName,
            client.Platform,
            client.IsCrawler);

        return outcome.Result;
    }

    /// <summary>
    /// Handles a zero-JS explicit attribution consent POST from an interstitial page (<c>POST /_dl/consent</c>).
    /// </summary>
    /// <param name="context">The incoming form submission request.</param>
    /// <param name="cancellationToken">Cancellation for replay-guard validation and store reads.</param>
    /// <returns>The updated interstitial page, or an error response.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public async Task<IResult> HandleConsentAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long started = Stopwatch.GetTimestamp();

        using Activity? span = EdgeActivitySource.StartResolve();

        DateTimeOffset now = _timeProvider.GetUtcNow();
        IPAddress? remoteIp = ClientRequestFactory.Canonical(context.Connection.RemoteIpAddress);
        string networkKey = EdgeRateLimitPartitions.NetworkKey(_ipHasher, remoteIp);

        if (!NotFoundEnumerationGuard.TryReadSource(context, networkKey, out NotFoundSource source))
        {
            EdgeLog.NotServed(_logger, "-", NotFoundReasons.UnusableHost);
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return InterstitialResults.NotFound();
        }

        string host = source.Host;

        if (await _guard.IsShadowBannedAsync(context, source, cancellationToken))
        {
            EdgeLog.NotServed(_logger, host, NotFoundReasons.ShadowBanned);
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return InterstitialResults.NotFound();
        }

        if (_tokenCodec is null
            || !MediaTypeHeaderValue.TryParse(context.Request.ContentType, out MediaTypeHeaderValue? type)
            || !type.MediaType.Equals(ConsentFormType, StringComparison.OrdinalIgnoreCase)
            || context.Request.ContentLength is > MaxConsentFormBytes)
        {
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return InterstitialResults.NotFound();
        }

        if (ConsentSignalReader.Read(context.Request, now) is { Attribution: false })
        {
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);

            return Results.Problem(
                title: "Global Privacy Control prohibits attribution consent.",
                statusCode: StatusCodes.Status403Forbidden,
                type: ProblemCodes.Forbidden);
        }

        if (await ReadConsentTokenAsync(context.Request, cancellationToken) is not { } submittedToken)
        {
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);
            return InterstitialResults.NotFound();
        }

        TokenValidationResult validation = await _tokenCodec.ValidateOnceAsync(
            submittedToken,
            ConsentTokenAudience,
            cancellationToken);

        if (!validation.IsValid && string.Equals(validation.Reason, TokenValidationResult.ReasonUnavailable, StringComparison.Ordinal))
        {
            Record(started, ResolveOutcomes.Unavailable, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);
            return DependencyUnavailable();
        }

        if (!validation.IsValid
            || validation.Payload?.Claims is not { } claims
            || !claims.TryGetValue(ConsentHostClaim, out string? tokenHost)
            || !string.Equals(tokenHost, host, StringComparison.OrdinalIgnoreCase)
            || !claims.TryGetValue(ConsentSlugClaim, out string? rawSlug)
            || !SlugPolicy.TryNormalize(rawSlug, out string slug)
            || SlugPolicy.IsReserved(slug))
        {
            Record(started, ResolveOutcomes.NotFound, CacheLevels.None, ClientContext.Empty, DecisionNames.NotFound);
            return InterstitialResults.NotFound();
        }

        LookupResult lookup = await LookupAsync(host, slug, cancellationToken);

        if (lookup.Failed)
        {
            Record(started, ResolveOutcomes.Unavailable, CacheLevels.Miss, ClientContext.Empty, DecisionNames.NotFound);
            return DependencyUnavailable();
        }

        LinkSnapshot? link = lookup.Link;
        string cacheLevel = lookup.FactoryRan ? CacheLevels.Miss : CacheLevels.Local;

        if (link is null || link.GetServeState(now) != LinkServeState.Servable)
        {
            Record(started, ResolveOutcomes.NotFound, cacheLevel, ClientContext.Empty, DecisionNames.NotFound);
            return InterstitialResults.NotFound();
        }

        ClientContext client = await ClassifyAsync(context, host, now, networkKey, cancellationToken);

        var signal = new ConsentSignal
        {
            Analytics = true,
            Attribution = true,
            Timestamp = now,
            Source = ConsentSignalReader.CmpSource,
        };

        ConsentDecision consent = ConsentGate.Evaluate(link.TenantConsentMode, link.DomainConsentMode, signal);
        string clickId = _clickIds.New(now);

        RoutingDecision decision;
        using (EdgeActivitySource.StartRoute())
        {
            decision = _routing.Evaluate(link.RoutingRules, client, consent, clickId);
        }

        ResolveOutcome outcome;
        using (EdgeActivitySource.StartRender())
        {
            outcome = decision.Kind switch
            {
                DecisionKind.Blocked => await BlockedAsync(host, cancellationToken),
                DecisionKind.Gone => await GoneAsync(host, cancellationToken),
                DecisionKind.Store => RedirectToStore(link, decision, client, consent, clickId),
                DecisionKind.Web => RedirectToWeb(link, decision, client, consent, clickId),
                DecisionKind.AppDirect when SafeUrl.Web(
                    RoutingUrlBuilder.BuildDeeplinkUrl(decision, link, CustomScheme(link, client), clickId, consent)) is { } universalLink =>
                    new ResolveOutcome(Results.Redirect(universalLink, permanent: false), ResolveOutcomes.Redirect, DecisionNames.AppOpen, Reason: null),

                // The same deny-by-default answer the GET gives for this decision: no rule matched, or
                // the stored rule set could not be read and the store handed over an empty one. Consent
                // to attribution is no reason to serve a page the link itself does not serve.
                DecisionKind.NotFound or DecisionKind.Preview => NotServed(client, NotFoundReasons.NoMatchingRule),
                _ => await InterstitialAsync(
                    host,
                    slug,
                    link,
                    decision,
                    client,
                    consent,
                    consentSignalPresent: true,
                    clickId,
                    probe: false,
                    cancellationToken),
            };
        }

        double elapsedSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        WriteClickEvent(link, client, consent, decision, outcome.DecisionName, clickId, now, networkKey, remoteIp, elapsedSeconds);

        if (string.Equals(outcome.Metric, ResolveOutcomes.Redirect, StringComparison.Ordinal))
        {
            context.Response.Headers.CacheControl = "no-store";
        }

        if (outcome.Reason is { } reason)
        {
            EdgeLog.NotServed(_logger, host, reason);
        }
        else
        {
            EdgeLog.Resolved(_logger, host, slug, outcome.DecisionName, cacheLevel, elapsedSeconds * 1000d);
        }

        _metrics.RecordResolve(
            elapsedSeconds,
            outcome.Metric,
            cacheLevel,
            ChannelNames.From(client.Channel),
            outcome.DecisionName,
            client.Platform,
            client.IsCrawler);

        return outcome.Result;
    }

    /// <summary>
    /// Reads the token of the consent form, the only body that a route of the edge node reads.
    /// </summary>
    /// <returns>
    /// The token, which is empty when the form has none, or <see langword="null"/> when the body is too large, does not
    /// arrive in time, or is not a form.
    /// </returns>
    /// <remarks>
    /// The body is counted as it arrives, because a request does not have to say its length. Nothing after the limit is
    /// kept.
    /// </remarks>
    private async ValueTask<string?> ReadConsentTokenAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        PipeReader body = request.BodyReader;

        try
        {
            // Not a token for the read: the server could not read the rest of the body anymore, and would log an error.
            using CancellationTokenSource tooSlow = new(LongestConsentForm, _timeProvider);
            using CancellationTokenRegistration end = tooSlow.Token.Register(body.CancelPendingRead);
            ReadResult read = await body.ReadAtLeastAsync(MaxConsentFormBytes + 1, cancellationToken);
            string? text = read.IsCanceled || read.Buffer.Length > MaxConsentFormBytes
                ? null
                : Encoding.UTF8.GetString(read.Buffer);

            body.AdvanceTo(read.Buffer.End);

            if (text is null)
            {
                return null;
            }

            using FormReader form = new(text)
            {
                ValueCountLimit = MaxConsentFormFields,
                KeyLengthLimit = MaxConsentFieldName,
                ValueLengthLimit = MaxConsentFieldValue,
            };

            return form.ReadForm().TryGetValue("token", out StringValues token) ? token.ToString() : string.Empty;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Charges a 404 to the enumeration budget and switches to 429 for the request that drains it.
    /// </summary>
    /// <remarks>
    /// The budget is charged after the response has been decided rather than in middleware, because it
    /// is a limit on the <em>outcome</em>: middleware runs before the handler and cannot know whether a
    /// request will find a link. It is a separate partition from the sliding window over all resolves,
    /// which is what keeps a legitimate campaign spike from exhausting the anti-enumeration budget and
    /// switching the defence off exactly when the service is most worth scanning.
    /// </remarks>
    private async ValueTask<ResolveOutcome> ChargeNotFoundBudgetAsync(
        ResolveOutcome outcome,
        NotFoundSource source,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(outcome.Metric, ResolveOutcomes.NotFound, StringComparison.Ordinal))
        {
            return outcome;
        }

        if (await _guard.RegisterAsync(source, cancellationToken) == NotFoundVerdict.WithinBudget)
        {
            return outcome;
        }

        return outcome with
        {
            Result = InterstitialResults.TooManyRequests(domain: null, _guard.ShadowBanWindow),
            Metric = ResolveOutcomes.RateLimited,
        };
    }

    /// <summary>
    /// The stampede-safe lookup: one cache read that falls through to at most one database
    /// query however many requests arrive for the same cold key at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The factory is a <c>static</c> lambda over an explicit state object, so the delegate is cached
    /// once in a static field and no closure is allocated per request. The one small object the state
    /// carries is a flag the factory sets, which is what tells the caller whether the request reached
    /// the database — the difference between the cache-hit latency bucket and the cache-miss bucket
    /// being measured rather than guessed.
    /// </para>
    /// <para>
    /// A miss is always re-stamped, whether or not it found anything, and both branches cost one cache
    /// write. A found link is re-stamped so that it also carries its tenant tag, which is what makes
    /// <c>ILinkCacheInvalidator.InvalidateTenantAsync</c> reach it — the tenant is not known until the
    /// row has been read, so it cannot be a tag on the original write. A miss that found nothing is
    /// re-stamped with the short negative expiry of <c>Kyberware:Edge:Cache:NegativeSeconds</c>: caching
    /// misses is not optional, since an enumeration scan is almost entirely misses and re-querying for
    /// each one turns the scan into a denial of service, but a cached miss must not outlive the
    /// creation of the link somebody is about to publish, and the ten-minute positive default would.
    /// </para>
    /// <para>
    /// The edge nodes of two releases can use the same shared level: during a rolling upgrade, and after a way back. A later
    /// release can have a routing action that this one does not know, and then this one can read no rule of the link. So it does
    /// not write such a link into the shared level: the nodes that know the action would answer <c>404</c> too. And it does not
    /// fail for an entry that it cannot read, but asks the database, whose reader gives a link without rules. In both cases, the
    /// level of this process keeps the link, so a visit does not cost a query each time.
    /// </para>
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An unavailable database must produce 503 and never 500, and cached links must " +
                        "keep resolving. The failure is logged and the branch returns an explicit unavailable result.")]
    private async ValueTask<LookupResult> LookupAsync(string host, string slug, CancellationToken cancellationToken)
    {
        var state = new LookupState(_links, host, slug);
        string key = LinkCacheKeys.Link(host, slug);

        try
        {
            _metrics.RecordLookup();

            LinkSnapshot? link;
            bool canShare = true;

            try
            {
                link = await ReadThroughAsync(key, state, _cacheOptions.LocalEntryOptions, cancellationToken);
            }
            catch (JsonException) when (!state.FactoryRan)
            {
                canShare = false;
                link = await ReadThroughAsync(key, state, _cacheOptions.ReloadEntryOptions, cancellationToken);
            }

            if (state.FactoryRan)
            {
                _metrics.RecordFactoryRun();

                if (link is null)
                {
                    // Shorten TTL on a negative miss (null) so a newly published link becomes
                    // visible within NegativeSeconds instead of waiting for DefaultEntryOptions.
                    await _cache.SetAsync<LinkSnapshot?>(
                        key,
                        null,
                        _cacheOptions.NegativeEntryOptions,
                        tags: [LinkCacheKeys.HostTag(host)],
                        cancellationToken: cancellationToken);
                }
                else
                {
                    // Attach the tenant tag once the owning tenant is known so
                    // ILinkCacheInvalidator.InvalidateTenantAsync evicts this link immediately. A stored link always has a
                    // default rule, so one without rules is one whose rules this release cannot read.
                    await _cache.SetAsync<LinkSnapshot?>(
                        key,
                        link,
                        canShare && link.RoutingRules.Count > 0 ? _cacheOptions.DefaultEntryOptions : _cacheOptions.LocalEntryOptions,
                        tags: [LinkCacheKeys.HostTag(host), LinkCacheKeys.TenantTag(link.TenantId)],
                        cancellationToken: cancellationToken);
                }
            }

            return new LookupResult(link, state.FactoryRan, Failed: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            EdgeLog.LookupFailed(_logger, host, exception);
            return new LookupResult(null, state.FactoryRan, Failed: true);
        }
    }

    /// <summary>Reads a link from the cache, or from the database when the levels that the options permit do not have it.</summary>
    private ValueTask<LinkSnapshot?> ReadThroughAsync(
        string key,
        LookupState state,
        HybridCacheEntryOptions options,
        CancellationToken cancellationToken) => _cache.GetOrCreateAsync(
            key,
            state,
            static (s, token) =>
            {
                s.FactoryRan = true;
                return s.Store.FindAsync(s.Host, s.Slug, token);
            },
            options,
            tags: [LinkCacheKeys.HostTag(state.Host)],
            cancellationToken: cancellationToken);

    /// <summary>
    /// Classifies the client and, when the user agent claims to be a crawler, confirms the claim.
    /// </summary>
    /// <remarks>
    /// An unconfirmed claim is not merely ignored: the context is rewritten so the request is routed as
    /// the ordinary browser it actually is, recorded with <c>is_bot=false</c> and
    /// <c>spoofed_bot=true</c>, and answered with a redirect rather than an Open Graph document. That
    /// combination is what stops a forged user agent from being a free
    /// switch for keeping clicks out of — or pushing them into — somebody's campaign numbers.
    /// </remarks>
    private async ValueTask<ClientContext> ClassifyAsync(
        HttpContext context,
        string host,
        DateTimeOffset now,
        string networkKey,
        CancellationToken cancellationToken)
    {
        using Activity? span = EdgeActivitySource.StartClassify();

        ClientRequest request = ClientRequestFactory.Create(context, host, now);
        ClientContext client = _classifier.Classify(request);

        if (!client.IsCrawler || client.CrawlerName is not { Length: > 0 } crawler)
        {
            return client;
        }

        if (await _botVerifier.IsGenuineAsync(crawler, client.RemoteIp, cancellationToken))
        {
            return client;
        }

        EdgeLog.SpoofedBot(_logger, crawler, networkKey);

        return client with
        {
            IsCrawler = false,
            IsSpoofedBot = true,
            CrawlerName = null,
            Channel = ClientChannel.Browser,
            DeviceClass = DeviceClass.Unknown,
        };
    }

    /// <summary>
    /// Turns the decision into a response.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every redirect is <c>permanent: false</c>, which is a 302.
    /// A 301 is cached indefinitely by browsers and by every intermediary in
    /// between, which would freeze an A/B split, outlive a campaign's expiry and survive a change of
    /// target — the three things a link exists to be able to do.
    /// </para>
    /// <para>
    /// Every target passes through <see cref="SafeUrl.Web(string?)"/> on its way out even though
    /// <see cref="RoutingUrlBuilder"/> already refuses to take one from a request parameter. The
    /// duplication is deliberate: it is a second, independent check that a hand-edited rule, a
    /// corrupted row or a future change to the builder would have to get past before a
    /// <c>javascript:</c> target or a header-splitting newline could reach a <c>Location</c> header.
    /// </para>
    /// </remarks>
    private async ValueTask<ResolveOutcome> RespondAsync(
        HttpContext context,
        string host,
        string slug,
        bool slugUsable,
        LinkSnapshot? link,
        LinkServeState state,
        RoutingDecision decision,
        ClientContext client,
        ConsentDecision consent,
        bool consentSignalPresent,
        string clickId,
        CancellationToken cancellationToken)
    {
        if (link is null)
        {
            return NotServed(client, slugUsable ? NotFoundReasons.NoSuchLink : NotFoundReasons.UnusableSlug);
        }

        switch (state)
        {
            case LinkServeState.Gone:
                // A quarantined link is withdrawn, not missing. 410 says the difference, and the
                // page carries the route to contest it.
                return await GoneAsync(host, cancellationToken);

            case LinkServeState.Expired:
                // An expired link with a configured landing page redirects there; without one it
                // is indistinguishable from a link that never existed.
                return SafeUrl.Web(link.ExpiredUrl) is { } expiredUrl
                    ? new ResolveOutcome(Results.Redirect(expiredUrl, permanent: false), ResolveOutcomes.Redirect, DecisionNames.Web, Reason: null)
                    : NotServed(client, NotFoundReasons.Expired);

            case LinkServeState.NotYetActive:
                return NotServed(client, NotFoundReasons.NotYetActive);

            case LinkServeState.NotFound:
                return NotServed(client, NotFoundReasons.Inactive);

            case LinkServeState.Servable:
                break;

            default:
                return NotServed(client, NotFoundReasons.NoSuchLink);
        }

        // A confirmed crawler gets a document in place of the redirect, because it does not follow one
        // reliably and runs no script. The document stands in for a destination, so it is served only
        // when the decision has one: a block, and a rule set that matched nothing, answer a crawler as
        // they answer a browser. The social fetchers cannot be confirmed at all, so anything a crawler
        // user agent could skip, any client could skip by sending one — and the preview's anchor would
        // hand it the target the rule withholds. A verified search crawler is matched against the rules
        // like anybody else, with its own address, language and the `crawler` channel: a kill switch, a
        // time window or a geo block for where it crawls from answers it with the noindex 410 page, and
        // a block scoped elsewhere leaves its preview alone. The rules were evaluated either way, so the
        // click stream records the variant that would have been served.
        if (client.IsCrawler && HasDestination(decision.Kind))
        {
            return new ResolveOutcome(
                InterstitialResults.OgPreview(
                    link,
                    await LoadDomainAsync(host, cancellationToken),
                    ShortLinkUrl.Build(host, slug),
                    RoutingUrlBuilder.BuildWebUrl(decision, link, client, clickId, consent)),
                ResolveOutcomes.Preview,
                DecisionNames.Preview,
                Reason: null);
        }

        switch (decision.Kind)
        {
            case DecisionKind.Blocked:
                // The owner's rule refused this request. Not an abuse finding, so not the quarantine page.
                return await BlockedAsync(host, cancellationToken);

            case DecisionKind.Interstitial:
                return await InterstitialAsync(host, slug, link, decision, client, consent, consentSignalPresent, clickId, IsProbe(context.Request), cancellationToken);

            case DecisionKind.AppDirect:
            {
                // An app-only rule has no store fallback. When the deep link is an absolute web URL it is
                // a Universal or App Link that the operating system claims on its own, so a 302 is both
                // correct and the fastest path; a custom scheme is not something a browser follows
                // reliably, so that case goes through the page with a real anchor instead.
                string? deeplink = RoutingUrlBuilder.BuildDeeplinkUrl(decision, link, CustomScheme(link, client), clickId, consent);

                return SafeUrl.Web(deeplink) is { } universalLink
                    ? new ResolveOutcome(Results.Redirect(universalLink, permanent: false), ResolveOutcomes.Redirect, DecisionNames.AppOpen, Reason: null)
                    : await InterstitialAsync(host, slug, link, decision, client, consent, consentSignalPresent, clickId, IsProbe(context.Request), cancellationToken);
            }

            case DecisionKind.Store:
                return RedirectToStore(link, decision, client, consent, clickId);

            case DecisionKind.Web:
                return RedirectToWeb(link, decision, client, consent, clickId);

            case DecisionKind.Gone:
                return await GoneAsync(host, cancellationToken);

            case DecisionKind.Preview:
            case DecisionKind.NotFound:
            default:
                // No rule matched and the set carried no default, or the stored set could not be read
                // and the store handed over an empty one. The validator refuses to store either, so
                // reaching this is a data integrity problem rather than a client one — and it still
                // ends in the deny-by-default answer.
                return NotServed(client, NotFoundReasons.NoMatchingRule);
        }
    }

    private static ResolveOutcome RedirectToStore(
        LinkSnapshot link,
        RoutingDecision decision,
        ClientContext client,
        ConsentDecision consent,
        string clickId)
    {
        string target = RoutingUrlBuilder.BuildStoreUrl(decision, link, client, clickId, consent);

        return SafeUrl.Web(target) is { } storeUrl
            ? new ResolveOutcome(
                Results.Redirect(storeUrl, permanent: false),
                ResolveOutcomes.Redirect,
                DecisionNames.From(DecisionKind.Store, client.Platform),
                Reason: null)
            : NotServed(client, NotFoundReasons.NoMatchingRule);
    }

    private static ResolveOutcome RedirectToWeb(
        LinkSnapshot link,
        RoutingDecision decision,
        ClientContext client,
        ConsentDecision consent,
        string clickId)
    {
        string target = RoutingUrlBuilder.BuildWebUrl(decision, link, client, clickId, consent);

        return SafeUrl.Web(target) is { } webUrl
            ? new ResolveOutcome(Results.Redirect(webUrl, permanent: false), ResolveOutcomes.Redirect, DecisionNames.Web, Reason: null)
            : NotServed(client, NotFoundReasons.NoMatchingRule);
    }

    /// <summary>
    /// Whether a decision sends the visitor somewhere, which is the only kind of decision a crawler's
    /// Open Graph document may stand in for.
    /// </summary>
    private static bool HasDestination(DecisionKind kind) =>
        kind is DecisionKind.Web or DecisionKind.Store or DecisionKind.AppDirect or DecisionKind.Interstitial;

    /// <summary>The 410 answer for a link withdrawn by abuse handling.</summary>
    private async ValueTask<ResolveOutcome> GoneAsync(
        string host,
        CancellationToken cancellationToken) =>
        new(
            InterstitialResults.Gone(await LoadDomainAsync(host, cancellationToken)),
            ResolveOutcomes.Gone,
            DecisionNames.Gone,
            Reason: null);

    /// <summary>The 410 answer for a request one of the link's own routing rules refuses.</summary>
    private async ValueTask<ResolveOutcome> BlockedAsync(
        string host,
        CancellationToken cancellationToken) =>
        new(
            InterstitialResults.Blocked(await LoadDomainAsync(host, cancellationToken)),
            ResolveOutcomes.Blocked,
            DecisionNames.Blocked,
            Reason: null);

    private async ValueTask<ResolveOutcome> InterstitialAsync(
        string host,
        string slug,
        LinkSnapshot link,
        RoutingDecision decision,
        ClientContext client,
        ConsentDecision consent,
        bool consentSignalPresent,
        string clickId,
        bool probe,
        CancellationToken cancellationToken)
    {
        bool storeBound = decision.Action is RoutingActionKind.AppOrStore or RoutingActionKind.StoreOnly;

        string fallback = storeBound
            ? RoutingUrlBuilder.BuildStoreUrl(decision, link, client, clickId, consent)
            : RoutingUrlBuilder.BuildWebUrl(decision, link, client, clickId, consent);

        // A claim code is shown only when it can work and the visitor has consented to attribution linking.
        // Redemption links the installation to this click, which the control plane allows only under the
        // `full` consent mode with explicit attribution consent. Under `aggregate_only`, `off`, before
        // consent, or when GPC/refusal declines attribution, no code is drawn or stored. Nor is a code
        // issued that the page will not show: switched off for the deployment, hidden by the page options,
        // or on a deployment whose interstitial degrades to a 302.
        string? claimCode = null;
        if (!probe
            && client.Platform == Platform.Ios
            && storeBound
            && consent.AllowClickIdLinking
            && _claimCodeOptions.Enabled
            && _interstitial is { Enabled: true, ShowClaimCode: true }
            && _claimCodes is not null
            && _claimCodeWriter is not null)
        {
            claimCode = await IssueClaimCodeAsync(_claimCodes, _claimCodeWriter, link, clickId, cancellationToken);
        }

        // Deferred consent paradox fix: when a tenant/domain allows full attribution consent, the store
        // target benefits from an attribution click id / iOS claim code, and no consent decision arrived
        // yet, emit a signed single-use POST form so the visitor can opt in without PII in URLs or JS.
        bool policyAllowsFull = link.TenantConsentMode == ConsentMode.Full
            && link.DomainConsentMode is null or ConsentMode.Full;

        string? consentToken = null;
        if (!probe
            && storeBound
            && claimCode is null
            && policyAllowsFull
            && !consent.AllowClickIdLinking
            && !consentSignalPresent
            && _tokenCodec is not null)
        {
            consentToken = _tokenCodec.Issue(
                ConsentTokenAudience,
                new Dictionary<string, string>(2, StringComparer.Ordinal)
                {
                    [ConsentHostClaim] = host,
                    [ConsentSlugClaim] = slug,
                },
                ConsentTokenLifetime);
        }

        return new ResolveOutcome(
            InterstitialResults.Page(
                link,
                decision,
                client,
                fallback,
                RoutingUrlBuilder.BuildDeeplinkUrl(decision, link, CustomScheme(link, client), clickId, consent),
                await LoadDomainAsync(host, cancellationToken),
                claimCode,
                consentToken,
                _claimCodeOptions.TtlMinutes),
            ResolveOutcomes.Interstitial,
            DecisionNames.Interstitial,
            Reason: null);
    }

    /// <summary>
    /// Draws a claim code for this click and stores it, drawing again when the tenant already holds the
    /// code live for another click.
    /// </summary>
    /// <returns>
    /// The stored code, or <see langword="null"/> when none could be stored, in which case the page is
    /// served without one.
    /// </returns>
    /// <remarks>
    /// A code is shown only once its row is stored for this click: a code the app cannot redeem is worse
    /// than none, and one whose row belongs to another click would attribute this install to that click.
    /// </remarks>
    private async ValueTask<string?> IssueClaimCodeAsync(
        ClaimCodeGenerator generator,
        IClaimCodeWriter writer,
        LinkSnapshot link,
        string clickId,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        try
        {
            for (int draw = 1; draw <= MaxClaimCodeDraws; draw++)
            {
                ClaimCodeCredential credential = generator.Create();
                var record = new ClaimCodeRecord
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = link.TenantId,
                    CodeHash = credential.Hash,
                    ClickId = string.IsNullOrEmpty(clickId) ? null : clickId,
                    LinkId = link.Id,
                    ExpiresAt = now + _claimCodeOptions.Ttl,
                    CreatedAt = now,
                };

                if (await writer.TryWriteAsync(record, cancellationToken))
                {
                    return credential.Code;
                }

                _metrics.RecordClaimCodeCollision(abandoned: draw == MaxClaimCodeDraws);
            }

            EdgeLog.ClaimCodeCollisionsExhausted(_logger, MaxClaimCodeDraws);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Failed to persist claim code for click {ClickId}; the page is served without one", clickId);
        }

        return null;
    }

    /// <summary>
    /// Reads the link domain's runtime configuration, which supplies branding and
    /// the fallback Open Graph metadata for the pages that need them.
    /// </summary>
    /// <remarks>
    /// Only an HTML response calls this, and the 404 page deliberately does not: a scan is answered with
    /// one unbranded document for one <c>Accept-Language</c> header, so the enumeration path stays at one
    /// cache lookup and nothing about the response varies with what exists on the host.
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Branding is cosmetic and must never fail a response. The failure is logged and the branch " +
                        "returns no configuration, which renders the neutral page — an explicit fallback.")]
    private async ValueTask<DomainRuntimeConfig?> LoadDomainAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            string key = LinkCacheKeys.Domain(host);
            var state = new DomainLookupState(_domains, host);
            DomainRuntimeConfig? config = await _cache.GetOrCreateAsync(
                key,
                state,
                static (s, token) =>
                {
                    s.FactoryRan = true;
                    return s.Store.GetDomainAsync(s.Host, token);
                },
                _cacheOptions.DefaultEntryOptions,
                tags: [LinkCacheKeys.HostTag(host)],
                cancellationToken: cancellationToken);

            if (state.FactoryRan && config is not null)
            {
                await _cache.SetAsync<DomainRuntimeConfig?>(
                    key,
                    config,
                    _cacheOptions.DefaultEntryOptions,
                    tags: [LinkCacheKeys.HostTag(host), LinkCacheKeys.TenantTag(config.TenantId)],
                    cancellationToken: cancellationToken);
            }

            return config;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            EdgeLog.LookupFailed(_logger, host, exception);
            return null;
        }
    }

    /// <summary>
    /// Builds the 404 response.
    /// </summary>
    /// <remarks>
    /// Composed identically for every reason. The reason travels to the debug log and to the click
    /// stream's <c>decision</c> column, and reaches the client in no form at all.
    /// </remarks>
    private static ResolveOutcome NotServed(ClientContext client, string reason) =>
        new(InterstitialResults.NotFound(), ResolveOutcomes.NotFound, DecisionNames.NotFound, reason);

    /// <summary>
    /// Queues the click event without blocking the response.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sink is a bounded channel with <c>DropWrite</c>: when the analytics layer falls behind the
    /// telemetry is thrown away and the redirect is still served. That trade is deliberate, and
    /// it is why this is <c>TryWrite</c> and not an <c>await</c>.
    /// </para>
    /// <para>
    /// Two independent ceilings limit the hash and the network prefix of the address: the deployment's
    /// <c>Kyberware:Privacy:IpStorage</c> and the per-request consent decision. Neither widens the other, so
    /// an operator who configured <c>none</c> stores neither even for a fully consenting visitor, and a
    /// visitor who refused attribution has no prefix stored however permissive the deployment is. Only the
    /// consent mode decides about the country and the region.
    /// </para>
    /// </remarks>
    private void WriteClickEvent(
        LinkSnapshot? link,
        ClientContext client,
        ConsentDecision consent,
        RoutingDecision decision,
        string decisionName,
        string clickId,
        DateTimeOffset now,
        string networkKey,
        IPAddress? remoteIp,
        double elapsedSeconds)
    {
        bool storeHash = consent.StoreIpHash && _privacy.AllowsIpHash && remoteIp is not null;

        bool storePrefix = consent.StoreIpPrefix
            && _privacy.AllowsIpPrefix
            && !string.Equals(networkKey, EdgeRateLimitPartitions.UnknownClientKey, StringComparison.Ordinal);

        // `off` keeps a click counter and nothing about the visitor: no
        // click identifier, no user agent, no geography, no language, no referrer. The row still
        // says which link was followed, when, and what the engine decided, which is the counter.
        bool describeVisitor = consent.EffectiveMode != ConsentMode.Off;
        string? deeplinkPath = describeVisitor ? decision.DeeplinkPath ?? link?.DeeplinkPath : null;

        var clickEvent = new ClickEvent
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            TenantId = link?.TenantId ?? Guid.Empty,
            LinkId = link?.Id ?? 0L,
            ClickId = describeVisitor ? clickId : string.Empty,
            IpHash = storeHash ? _ipHasher.Hash(remoteIp!, now) : null,
            IpPrefix = storePrefix ? networkKey : null,
            UaFamily = describeVisitor ? client.UaFamily : null,
            OsFamily = describeVisitor ? client.OsFamily : null,
            OsVersion = describeVisitor ? client.OsVersion : null,
            DeviceClass = describeVisitor ? DeviceClassName(client.DeviceClass) : null,
            Country = describeVisitor ? client.Country : null,
            Region = describeVisitor ? client.Region : null,
            Language = describeVisitor ? client.Language : null,
            ReferrerHost = describeVisitor ? client.ReferrerHost : null,
            Channel = ChannelNames.From(client.Channel),
            Decision = decisionName,
            AbBucket = decision.AbBucket,
            ConsentMode = ConsentModeName(consent.EffectiveMode),
            IsBot = client.IsCrawler,
            SpoofedBot = client.IsSpoofedBot,
            LatencyMs = (short)Math.Clamp(Math.Round(elapsedSeconds * 1000d), 0d, short.MaxValue),
            Extra = string.IsNullOrEmpty(deeplinkPath)
                ? null
                : new Dictionary<string, string>(1, StringComparer.Ordinal)
                {
                    [DapperClickLookup.DeeplinkPathKey] = deeplinkPath,
                },
        };

        // A dropped event changes nothing here. The sink counts it, and the writer behind the sink logs
        // it: a line per request would come exactly when the instance is already overloaded.
        _ = _sink.TryWrite(clickEvent);
    }

    /// <summary>
    /// Whether the request must leave no trace: a decision preview, or a <c>HEAD</c>, which
    /// asks whether the link exists without following it. Neither is a click, and neither is shown a
    /// claim code, so neither may store one.
    /// </summary>
    private bool IsProbe(HttpRequest request) => HttpMethods.IsHead(request.Method) || IsPreview(request);

    /// <summary>Whether the request asked for a decision preview.</summary>
    private bool IsPreview(HttpRequest request) =>
        request.Query.TryGetValue(_options.PreviewQueryKey, out StringValues values) &&
        values.Count > 0 &&
        string.Equals(values[0], _options.PreviewQueryValue, StringComparison.Ordinal);

    /// <summary>Records a resolve that ended before the pipeline reached a decision.</summary>
    private void Record(long started, string metric, string cacheLevel, ClientContext client, string decisionName) =>
        _metrics.RecordResolve(
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            metric,
            cacheLevel,
            ChannelNames.From(client.Channel),
            decisionName,
            client.Platform,
            client.IsCrawler);

    /// <summary>
    /// The 503 answer for a lookup that could not complete.
    /// </summary>
    /// <remarks>
    /// 503 and never 500: the request was well formed and the service is temporarily unable to answer
    /// it, which is a difference every load balancer and every client retry policy acts on. Cached
    /// links keep resolving throughout, which is the property the chaos test asserts.
    /// </remarks>
    private static IResult DependencyUnavailable() =>
        Results.Problem(
            title: "The link store is temporarily unavailable.",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            type: ProblemCodes.DependencyUnavailable);

    /// <summary>Maps a non-servable state onto the decision the click stream records.</summary>
    private static RoutingDecision ServeStateDecision(LinkServeState state) =>
        state == LinkServeState.Gone ? RoutingDecision.Gone : RoutingDecision.NotFound;

    /// <summary>The custom URI scheme of the platform the client is on, if the link declares one.</summary>
    private static string? CustomScheme(LinkSnapshot link, ClientContext client) => client.Platform switch
    {
        Platform.Ios => link.IosCustomScheme,
        Platform.Android => link.AndroidCustomScheme,
        _ => null,
    };

    /// <summary>Lowercase device class names, as the click stream spells them.</summary>
    private static string DeviceClassName(DeviceClass deviceClass) => deviceClass switch
    {
        DeviceClass.Phone => "phone",
        DeviceClass.Tablet => "tablet",
        DeviceClass.Desktop => "desktop",
        DeviceClass.Bot => "bot",
        _ => "unknown",
    };

    /// <summary>Lowercase consent mode names, as the click stream spells them.</summary>
    private static string ConsentModeName(ConsentMode mode) => mode switch
    {
        ConsentMode.Full => "full",
        ConsentMode.AggregateOnly => "aggregate_only",
        _ => "off",
    };

    /// <summary>
    /// State handed to the cache factory so that the factory delegate can stay <c>static</c>.
    /// </summary>
    /// <remarks>
    /// A class rather than a tuple only because the factory has to report back that it ran. Everything
    /// else it needs is immutable and travels in the same object, so the request allocates this one
    /// small instance and no closure.
    /// </remarks>
    private sealed class DomainLookupState(IDomainConfigStore store, string host)
    {
        public IDomainConfigStore Store { get; } = store;

        public string Host { get; } = host;

        public bool FactoryRan { get; set; }
    }

    private sealed class LookupState(ILinkStore store, string host, string slug)
    {
        internal ILinkStore Store { get; } = store;

        internal string Host { get; } = host;

        internal string Slug { get; } = slug;

        internal bool FactoryRan { get; set; }
    }

    /// <summary>Result of the cache lookup.</summary>
    private readonly record struct LookupResult(LinkSnapshot? Link, bool FactoryRan, bool Failed);

    /// <summary>The response plus everything the metrics, the log and the click stream need about it.</summary>
    private readonly record struct ResolveOutcome(IResult Result, string Metric, string DecisionName, string? Reason);
}
