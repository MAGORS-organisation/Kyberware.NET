using System.Globalization;
using System.IO.Pipelines;
using System.Text.Json;
using System.Threading.RateLimiting;

using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// The SDK facing endpoints, and the one that gives a server of the tenant a claim code.
/// </summary>
/// <remarks>
/// <para>
/// The SDK routes are deliberately not under <c>/api/v1</c>. The control plane API is
/// operated by people with credentials that can change configuration; these are called by an
/// application binary on a device, with a key that anybody who downloads the application can
/// extract. Different prefix, different authentication scheme, different limits — the separation
/// is the trust boundary between the two made structural. <c>POST /api/v1/claim-codes</c> is on the
/// other side of this boundary: a server calls it, with an API key.
/// </para>
/// <para>
/// Both SDK routes read and write through the source generated
/// <see cref="AttributionJsonContext"/> rather than through the framework's binder. That is what
/// a path that is allowed sixty calls a minute per installation needs (no reflection on the hot path),
/// and it also pins the wire format to snake_case in this module regardless of what any other
/// slice configures globally.
/// </para>
/// <para>
/// Both take their rate limit lease <em>after</em> the body is parsed, because both
/// limits are keyed on <c>install_id</c> and that value arrives in the body. The rate limiting middleware
/// runs long before a body is read, so a middleware policy would have to buffer and parse every
/// request just to find its partition key — exactly the work the limit exists to prevent.
/// </para>
/// </remarks>
public static class AttributionEndpointExtensions
{
    /// <summary>Largest body of <c>POST /api/v1/claim-codes</c>, in bytes. It has two short texts.</summary>
    private const int MaxClaimCodeRequestBytes = 32 * 1024;

    /// <summary>
    /// Maps the SDK routes under <c>/v1</c>, and <c>POST /api/v1/claim-codes</c>.
    /// </summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapAttribution(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        string smallBody = string.Create(
            CultureInfo.InvariantCulture, $" The body can have at most {AttributionRateLimiters.LargeBodyBytes / 1024} KiB.");

        // The SDK routes carry their own limiters, keyed on install_id and acquired inside the
        // handlers because that value arrives in the body. The middleware's safety net is switched
        // off for them deliberately: it partitions by credential, and one SDK key is shared by every
        // installation of an application, so a tenant-wide request budget would throttle a hundred
        // thousand devices against a limit defined per device.
        RouteGroupBuilder sdk = app.MapGroup("/v1")
            .WithTags("SDK")
            .RequireCors(ControlCoreServiceCollectionExtensions.SdkCorsPolicy)
            .DisableRateLimiting();

        sdk.MapPost("/resolve", ResolveAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("ResolveInstall")
            .WithSummary("Finds the click that led to an installation.")
            .WithDescription(
                "An SDK calls it at the first start of an app. The answer says which method made the match, and how certain "
                + "it is. An installation without a match gets `200` with `matched: false`. Only a request with the "
                + "attribution consent gets a match, and only when the consent mode of the tenant and of the domain of the "
                + "short link is `full`. Each other request gets `matched: false`. If a match is stored, it stays stored, and "
                + "`expires_in` is not zero. In the consent mode `off`, the control plane reads and stores nothing.\n\n"
                + "An installation can make 5 calls in one hour. A caller network (`/24` or `/48`) can make 600 calls in one "
                + "minute for each tenant (`Kyberware:RateLimits:ResolvePerNetworkPerMinute`, `0` switches this limit off). "
                + "For each tenant, all clients without a public address together have 20 times this limit. The users of a server "
                + "that relays the calls from one public address share the limit of one network, so raise it or switch it off."
                + smallBody)
            .Accepts<ResolveRequestDto>("application/json")
            .Produces<ResolveResponseDto>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/resolve-link", ResolveLinkAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("ResolveLinkContext")
            .WithSummary("Says what an app must open for a short link.")
            .WithDescription(
                "An SDK calls it when the operating system opens the app with a short link (Universal Link or App Link). "
                + "The answer has the deep link path for the platform, and the parameters of the short link. This route "
                + "stores nothing: the SDK reports the opening as the event `link_open` to `/v1/events`.\n\n"
                + "An installation can make 60 calls at once and 30 calls in one minute. Without `install_id`, this is the "
                + "limit of the caller network: 30 calls in one minute. A caller network (`/24` or `/48`) can also make 600 "
                + "calls in one minute for each tenant (`Kyberware:RateLimits:LinkResolvePerNetworkPerMinute`, `0` switches "
                + "this limit off). For each 30 calls of this limit, a network can name one unknown slug: 20 for 600. A slug on "
                + "a domain of the tenant is unknown when no short link has it. It is also unknown when its short link is "
                + "switched off, has not started, has ended, or is in quarantine. The same slug counts once. The slugs of "
                + "`link_open` events and of `/v1/login-hints` count too. After these, each call of the network is refused until "
                + "the minute is over. For each tenant, all clients without a public address together have 20 times the calls and "
                + "20 times the unknown slugs of one network. The users of a server that relays the calls from one public address "
                + "share the limit of one network, so raise it. With `0`, each person who has an SDK key can test any number of "
                + "slugs."
                + smallBody)
            .Accepts<ResolveLinkRequestDto>("application/json")
            .Produces<ResolveResponseDto>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/events", RecordAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("RecordSdkEvents")
            .WithSummary("Stores a batch of events of an app or a web page.")
            .WithDescription(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A batch has at most {EventBatchDto.MaxEventsPerBatch} events, and its body has at most {new AttributionOptions().MaxRequestBytes / (1024 * 1024)} MiB. ")
                + "Send the batch again with the same `ts` when you get no answer, or when the answer is `408`, `429`, or `5xx`. "
                + "When an installation sends an event with the same `ts` and the same content again, the control plane does not "
                + "store it a second time. `accepted` counts it too. An event without `ts` is a new one in each request. Equal "
                + "events in one batch are all stored.\n\n"
                + "The event `link_open` reports that the operating system opened the app "
                + "with a short link (Universal Link or App Link). No other request tells Kyberware about it. If the URL is a "
                + "short link of the tenant, the control plane makes an attribution `direct_open` with the confidence "
                + "1.00.\n\n"
                + "`rejected` counts the events that the control plane did not store:\n\n"
                + "- each event in the consent mode `off`, and a `link_open` with a URL on a domain whose own consent mode is "
                + "`off`;\n"
                + "- an event with a `type` that the control plane does not know;\n"
                + string.Create(
                    CultureInfo.InvariantCulture,
                    $"- an event with a `ts` that is older than {RecordEvents.PastTolerance.TotalDays} days, or more than {RecordEvents.FutureTolerance.TotalMinutes} minutes in the future;\n")
                + string.Create(
                    CultureInfo.InvariantCulture,
                    $"- an event with a `value` of {RecordEvents.MaxEventValue:N0} or more, or of -{RecordEvents.MaxEventValue:N0} or less;\n")
                + "- an event with the character U+0000 in its name or its properties, or with half of a character (one UTF-16 "
                + "surrogate) in a text.\n\n"
                + "Each event counts for the limits. An installation can send 120 events at once and 60 events in one minute. "
                + "A caller network (`/24` or `/48`) can send 6,000 events in one minute for each tenant "
                + "(`Kyberware:RateLimits:EventsPerNetworkPerMinute`, `0` switches this limit off). For this limit, a batch counts "
                + "as at least one event for each 10 KiB. For each tenant, all clients without a public address together have 20 "
                + "times this limit. The users of a server that relays the events from one public address share the limit of one "
                + "network, so raise it or switch it off. A `link_open` with an unknown slug counts for the limit of "
                + "`/v1/resolve-link`. When a network has named too many of them, its `link_open` events make no attribution "
                + "until the minute is over. The control plane stores these events as usual, and the answer does not change.\n\n"
                + string.Create(
                    CultureInfo.InvariantCulture,
                    $"A batch of more than {AttributionRateLimiters.LargeBodyBytes / 1024} KiB must arrive in {AttributionRateLimiters.LongestArrival.TotalSeconds} seconds, or it gets `408`. It gets `429` when the control plane handles too many such batches at the same moment."))
            .Accepts<EventBatchDto>("application/json")
            .Produces<EventBatchAcceptedDto>(StatusCodes.Status202Accepted, "application/json")
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/login-hints", RecordLoginHintAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("RecordLoginHint")
            .WithSummary("Stores a login hint: the connection of a click with an account.")
            .WithDescription(
                "Call it when a visitor of your website signs in after a click on a short link. When the same account signs "
                + "in to your app, `POST /v1/resolve` with the same `login_key` finds the click, and `match_type` is `login`. "
                + "Send the login key of the account in `login_key`, and send `click_id` or `url` for the click. Without the "
                + "attribution consent, or when a consent mode does not permit the connection, the control plane stores "
                + "nothing, and `accepted` is `false`. A login hint is valid for 24 hours "
                + "(`Kyberware:Attribution:LoginWindowHours`). A caller network can make 60 calls in one minute for each "
                + "tenant.\n\n"
                + "When the control plane needs `url`, an unknown slug gets `404`, and it counts for the limit of "
                + "`/v1/resolve-link`. When a network has named too many of them, each call that needs `url` gets `429` until the "
                + "minute is over."
                + smallBody)
            .Accepts<LoginHintRequestDto>("application/json")
            .Produces<LoginHintResponseDto>(StatusCodes.Status202Accepted, "application/json")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // The handler has a limit of its own for each tenant (Kyberware:RateLimits:ClaimCodeIssuePermitLimit). A policy of
        // the middleware would be a second, lower limit for an operator that raised it.
        app.MapPost("/api/v1/claim-codes", IssueClaimCodeAsync)
            .WithTags("Claim codes")
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .DisableRateLimiting()
            .WithMetadata(new RequestSizeLimitAttribute(MaxClaimCodeRequestBytes))
            .WithName("IssueClaimCode")
            .WithSummary("Makes a claim code for a click, for a page of your own server.")
            .WithDescription(
                "The edge node makes the claim codes of its interstitials itself. Use this route when a page of your own "
                + "shows the code. Send the value of the parameter `dl_cid` of a visitor who gave the attribution consent. "
                + "The visitor types the code into the app, and the code works one time. Only this answer has the code, "
                + "because the control plane stores its hash. Thus the route has no `Idempotency-Key`: a repeated request "
                + "gives a new code.\n\n"
                + "The code belongs to the short link of the stored click. `link_id` counts only while the click is not "
                + "stored. The edge node stores a click shortly after the redirect, normally in less than a second, and a "
                + "click that is not stored yet gets a code too. A text that is no click identifier of this installation gets "
                + "`400`. A click of another tenant gets `404`, and so does a `link_id` that your tenant does not have, also "
                + "when the click is stored.\n\n"
                + "Without the consent mode `full` of the tenant and of the domain of the short link, the answer is `400` "
                + "with the reason `consent_mode`. When the short link is not known, the strictest consent mode of all "
                + "domains of the tenant decides. If your domains have different consent modes, send `link_id`, or call the "
                + "route again after a second.")
            .Produces<ClaimCodeResponse>(StatusCodes.Status201Created, "application/json")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return app;
    }

    /// <summary>Handles <c>POST /v1/resolve</c>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="resolve">The engine.</param>
    /// <param name="limiters">The SDK rate limiters.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Attribution options.</param>
    /// <param name="limits">The configured rate limits, quoted back in the refusal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer, or a problem document.</returns>
    private static async Task<IResult> ResolveAsync(
        HttpContext context,
        ResolveInstall resolve,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        IOptionsMonitor<AttributionOptions> options,
        IOptionsMonitor<AttributionRateLimitOptions> limits,
        CancellationToken cancellationToken)
    {
        if (!context.TryGetSdkCaller(out SdkCaller caller))
        {
            metrics.Rejected("unauthenticated");
            return AttributionProblem.Unauthenticated();
        }

        AttributionOptions current = options.CurrentValue;

        BodyResult<ResolveRequestDto> body = await ReadBodyAsync(
            context,
            current.MaxSmallRequestBytes,
            AttributionJsonContext.Default.ResolveRequestDto,
            cancellationToken);

        if (body.Problem is { } problem)
        {
            return problem;
        }

        ResolveRequestDto request = body.Value!;

        if (!TryValidateInstallId(request.InstallId, current.MaxInstallIdLength, out IResult? invalid))
        {
            return invalid;
        }

        // The network is charged first, so that a call it refuses does not also spend one of the
        // installation's few resolves.
        string networkKey = limiters.KeyOf(caller.TenantId, context.Connection.RemoteIpAddress);

        using (RateLimitLease network = await limiters.AcquireResolveFromNetworkAsync(networkKey, cancellationToken))
        {
            if (!network.IsAcquired)
            {
                metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(network),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"This network may resolve {limits.CurrentValue.ResolvePerNetworkPerMinute * AttributionRateLimiters.NetworksOf(networkKey)} installations per minute. Back off and retry."));
            }
        }

        using RateLimitLease lease = await limiters.AcquireResolveAsync(
            TenantInstallKey(caller.TenantId, request.InstallId),
            cancellationToken);

        if (!lease.IsAcquired)
        {
            metrics.Rejected("rate_limited");

            AttributionRateLimitOptions configured = limits.CurrentValue;

            return AttributionProblem.RateLimited(
                AttributionRateLimiters.RetryAfter(lease),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"An installation can send {configured.ResolvePermitLimit} requests to this route in {configured.ResolveWindowMinutes} minutes. Keep the answer, and ask again only with new evidence, for example a claim code."));
        }

        // The limit above is keyed on install_id, which the caller chooses: it bounds a correct SDK,
        // not somebody guessing six-letter codes with a fresh install_id per guess. Guessing is
        // bounded by where it comes from instead, and only wrong codes are charged.
        bool presentsClaimCode = !string.IsNullOrWhiteSpace(request.ClaimCode);

        if (presentsClaimCode && await limiters.IsClaimCodeGuessingBlockedAsync(networkKey, cancellationToken))
        {
            metrics.Rejected("rate_limited");

            return AttributionProblem.RateLimited(
                limiters.ClaimCodeFailureWindow,
                "Too many claim codes from this network were wrong. Wait a moment and try again.");
        }

        ResolveOutcome outcome = await resolve.ExecuteAsync(
            request,
            caller,
            context.Connection.RemoteIpAddress,
            cancellationToken);

        if (outcome.ClaimCodeError is { } status)
        {
            if (status != ClaimCodeStatus.Disabled)
            {
                await limiters.RegisterClaimCodeFailureAsync(networkKey, cancellationToken);
            }

            return ClaimCodeProblem(status);
        }

        return outcome.Response is { } response
            ? TypedResults.Json(response, AttributionJsonContext.Default.ResolveResponseDto)
            : AttributionProblem.DependencyUnavailable(
                "The attribution store did not answer; the installation was neither matched nor recorded.");
    }

    /// <summary>Handles <c>POST /v1/events</c>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="events">The use case.</param>
    /// <param name="limiters">The SDK rate limiters.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Attribution options.</param>
    /// <param name="limits">The configured rate limits, quoted back in the refusal.</param>
    /// <param name="timeProvider">Clock for the arrival of a large body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>202 with the accepted and rejected counts, or a problem document.</returns>
    private static async Task<IResult> RecordAsync(
        HttpContext context,
        RecordEvents events,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        IOptionsMonitor<AttributionOptions> options,
        IOptionsMonitor<AttributionRateLimitOptions> limits,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!context.TryGetSdkCaller(out SdkCaller caller))
        {
            metrics.Rejected("unauthenticated");
            return AttributionProblem.Unauthenticated();
        }

        AttributionOptions current = options.CurrentValue;

        // install_id is the caller's choice, so its limit does not bound a client that sends a new one with every batch.
        string networkKey = limiters.KeyOf(caller.TenantId, context.Connection.RemoteIpAddress);

        long size = 0;
        BodyResult<EventBatchDto> body = await ReadBodyAsync(
            context,
            current.MaxRequestBytes,
            EventConverter.Batch,
            cancellationToken,
            async () =>
            {
                (size, IResult? refusal) =
                    await ReceiveAsync(context, current.MaxRequestBytes, networkKey, limiters, metrics, timeProvider, cancellationToken);

                return refusal;
            });

        if (body.Problem is { } problem)
        {
            return problem;
        }

        EventBatchDto batch = body.Value!;

        if (!TryValidateInstallId(batch.InstallId, current.MaxInstallIdLength, out IResult? invalid))
        {
            return invalid;
        }

        if (batch.Events is not { Count: > 0 })
        {
            return AttributionProblem.Validation("The batch must carry at least one event.");
        }

        if (batch.Events.Count > EventBatchDto.MaxEventsPerBatch)
        {
            return AttributionProblem.Validation(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A batch carries at most {EventBatchDto.MaxEventsPerBatch} events."));
        }

        // The caller's network first, for the same reason as on resolve.
        using (RateLimitLease network = await limiters.AcquireEventsFromNetworkAsync(
                   networkKey,
                   AttributionRateLimiters.CostOf(batch.Events.Count, size),
                   cancellationToken))
        {
            if (!network.IsAcquired)
            {
                metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(network),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"This network may send {limits.CurrentValue.EventsPerNetworkPerMinute * AttributionRateLimiters.NetworksOf(networkKey)} events per minute. Back off exponentially and retry."));
            }
        }

        // One permit per event, not one per request. Sixty requests a minute carrying a hundred
        // events each would be six thousand events a minute, which is not what the limit intends.
        using RateLimitLease lease = await limiters.AcquireEventsAsync(
            TenantInstallKey(caller.TenantId, batch.InstallId),
            batch.Events.Count,
            cancellationToken);

        if (!lease.IsAcquired)
        {
            metrics.Rejected("rate_limited");

            return AttributionProblem.RateLimited(
                AttributionRateLimiters.RetryAfter(lease),
                "The event budget of this installation is spent. Back off exponentially and retry.");
        }

        EventBatchOutcome outcome = await events.ExecuteAsync(batch, caller, networkKey, cancellationToken);

        return TypedResults.Json(
            new EventBatchAcceptedDto
            {
                Accepted = outcome.Accepted,
                Rejected = outcome.Rejected,
            },
            AttributionJsonContext.Default.EventBatchAcceptedDto,
            statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>Handles <c>POST /api/v1/claim-codes</c>.</summary>
    /// <param name="request">The click, and its link if the caller knows it.</param>
    /// <param name="context">The request, for the authenticated caller.</param>
    /// <param name="claimCodes">Knows whether claim codes are switched on.</param>
    /// <param name="issue">The use case.</param>
    /// <param name="limiters">The limiters of the module, for the limit of this route.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the code, or a problem document.</returns>
    /// <remarks>
    /// The caller is a server of the tenant that shows the code on a page of its own. It stores a code that connects an
    /// installation with a click, so it needs the right to write links, and not only the right to read them. The edge does
    /// not call this route: it stores the codes of its interstitial itself.
    /// </remarks>
    private static async Task<IResult> IssueClaimCodeAsync(
        IssueClaimCodeRequest request,
        HttpContext context,
        ClaimCodeService claimCodes,
        IssueClaimCode issue,
        AttributionRateLimiters limiters,
        CancellationToken cancellationToken)
    {
        KyberwareCaller caller = context.RequireKyberwareCaller();

        if (!claimCodes.Enabled)
        {
            return AttributionProblem.ClaimCodeInvalid(
                ProblemReasons.Disabled,
                "Claim codes are switched off for this deployment (Kyberware:Attribution:ClaimCode:Enabled).",
                canReissue: false);
        }

        if (string.IsNullOrWhiteSpace(request.ClickId) || request.ClickId.Length > IssueClaimCode.MaxClickIdLength)
        {
            return KyberwareProblem.Validation(
                "click_id",
                string.Create(CultureInfo.InvariantCulture, $"A click identifier of at most {IssueClaimCode.MaxClickIdLength} characters is required."));
        }

        long? linkId = null;

        if (!string.IsNullOrWhiteSpace(request.LinkId))
        {
            if (!LinkId.TryParse(request.LinkId, out long parsed))
            {
                return KyberwareProblem.Validation("link_id", "The link identifier must be a 64 bit integer in decimal.");
            }

            linkId = parsed;
        }

        using RateLimitLease lease = await limiters.AcquireClaimCodeIssueAsync(
            caller.TenantId.ToString(),
            cancellationToken);

        if (!lease.IsAcquired)
        {
            return AttributionProblem.RateLimited(
                AttributionRateLimiters.RetryAfter(lease),
                "Too many claim codes have been issued for this tenant. Retry shortly.");
        }

        ClaimCodeIssueOutcome outcome = await issue.ExecuteAsync(
            caller.TenantId,
            request.ClickId.Trim(),
            linkId,
            cancellationToken);

        return outcome.Status switch
        {
            ClaimCodeIssueStatus.Issued => TypedResults.Json(
                outcome.Response,
                AttributionJsonContext.Default.ClaimCodeResponse,
                statusCode: StatusCodes.Status201Created),

            ClaimCodeIssueStatus.LinkNotFound =>
                KyberwareProblem.NotFound("There is no link with that identifier."),

            ClaimCodeIssueStatus.ClickNotFound =>
                KyberwareProblem.NotFound("Click not found."),

            ClaimCodeIssueStatus.ClickIdInvalid =>
                KyberwareProblem.Validation("click_id", "This is no click identifier. Send the value of dl_cid without a change."),

            _ => AttributionProblem.ClaimCodeInvalid(
                ProblemReasons.ConsentMode,
                "A claim code needs the consent mode full, for the tenant and for the domain of the link. If the link "
                    + "is not known, each domain of the tenant counts.",
                canReissue: false),
        };
    }

    /// <summary>A parsed body, or the problem document that explains why there is none.</summary>
    /// <typeparam name="T">The body type.</typeparam>
    /// <param name="Value">The parsed body when parsing succeeded.</param>
    /// <param name="Problem">The problem document when it did not.</param>
    private readonly record struct BodyResult<T>(T? Value, IResult? Problem);

    /// <summary>
    /// Reads and deserializes a bounded JSON body through the source generated context.
    /// </summary>
    /// <typeparam name="T">The body type.</typeparam>
    /// <param name="context">The request.</param>
    /// <param name="maxBytes">Largest body accepted, from configuration.</param>
    /// <param name="typeInfo">Source generated metadata for <typeparamref name="T"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="receive">Waits for the body first, and gives a problem document when this replica does not take it.</param>
    /// <returns>The body, or a problem document.</returns>
    /// <remarks>
    /// The limit is applied twice: once against <c>Content-Length</c>, which refuses an oversized
    /// body before a byte of it is read, and once on the request body feature, which catches a
    /// chunked body that lied about its size. Neither check trusts the other.
    /// </remarks>
    private static async Task<BodyResult<T>> ReadBodyAsync<T>(
        HttpContext context,
        int maxBytes,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken,
        Func<Task<IResult?>>? receive = null)
    {
        if (context.Request.ContentLength is { } declared && declared > maxBytes)
        {
            return new BodyResult<T>(default, AttributionProblem.PayloadTooLarge(maxBytes));
        }

        IHttpMaxRequestBodySizeFeature? sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();

        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize = maxBytes;
        }

        try
        {
            if (receive is not null && await receive() is { } refusal)
            {
                return new BodyResult<T>(default, refusal);
            }

            T? value = await JsonSerializer.DeserializeAsync(context.Request.BodyReader, typeInfo, cancellationToken);

            return value is null
                ? new BodyResult<T>(default, AttributionProblem.Validation("A JSON object is required."))
                : new BodyResult<T>(value, null);
        }
        catch (JsonException)
        {
            // The parser's message quotes the offending input, which is attacker controlled text;
            // it is deliberately not echoed back or logged.
            return new BodyResult<T>(default, AttributionProblem.Validation("The request body is not valid JSON."));
        }
        catch (BadHttpRequestException exception)
        {
            // A phone that loses its network in the middle of a request gets 408. After a 413, an SDK would drop its events.
            return new BodyResult<T>(
                default,
                exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? AttributionProblem.PayloadTooLarge(maxBytes)
                    : KyberwareProblem.ForStatus(exception.StatusCode));
        }
    }

    /// <summary>
    /// Waits for a body. One of more than <see cref="AttributionRateLimiters.LargeBodyBytes"/> must be complete, and it waits for its turn.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="maxBytes">Largest body accepted, from configuration.</param>
    /// <param name="network">Tenant and truncated network prefix of the caller.</param>
    /// <param name="limiters">Has the places for large bodies.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The bytes of the body, and a problem document when this replica does not take it.</returns>
    /// <remarks>
    /// The start of the body says whether it is a large one, because a proxy can remove <c>Content-Length</c>. A large body
    /// is parsed only when it is complete, so a slow client does not hold up the others. It keeps its place until the request
    /// ends: the parsed events need more memory than the body.
    /// </remarks>
    private static async Task<(long Size, IResult? Refusal)> ReceiveAsync(
        HttpContext context,
        int maxBytes,
        string network,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        PipeReader body = context.Request.BodyReader;
        ReadResult start = await body.ReadAtLeastAsync(AttributionRateLimiters.LargeBodyBytes + 1, cancellationToken);
        long size = start.Buffer.Length;
        body.AdvanceTo(start.Buffer.Start, start.Buffer.End);

        if (size <= AttributionRateLimiters.LargeBodyBytes)
        {
            return (size, null);
        }

        foreach (RateLimitLease place in limiters.AcquireLargeBody(network))
        {
            context.Response.RegisterForDispose(place);

            if (!place.IsAcquired)
            {
                metrics.Rejected("rate_limited");

                return (0, AttributionProblem.RateLimited(
                    TimeSpan.FromSeconds(5),
                    "The control plane handles too many large requests at this moment. Send the request again, or send fewer events in one batch."));
            }
        }

        // Not a token for the read: the server could not read the rest of the body anymore, and would log an error.
        using CancellationTokenSource tooSlow = new(AttributionRateLimiters.LongestArrival, timeProvider);
        using CancellationTokenRegistration end = tooSlow.Token.Register(body.CancelPendingRead);
        ReadResult whole = await body.ReadAtLeastAsync(maxBytes + 1, cancellationToken);
        size = whole.Buffer.Length;
        body.AdvanceTo(whole.Buffer.Start, whole.Buffer.End);

        if (whole.IsCanceled)
        {
            return (0, KyberwareProblem.ForStatus(StatusCodes.Status408RequestTimeout));
        }

        context.Response.RegisterForDispose(await limiters.WaitForLargeBodyAsync(cancellationToken));

        return (size, null);
    }

    /// <summary>Validates the installation identifier every SDK call is keyed on.</summary>
    /// <param name="installId">The identifier as received.</param>
    /// <param name="maxLength">Longest identifier accepted, from configuration.</param>
    /// <param name="problem">The problem document when the identifier is unusable.</param>
    /// <returns><see langword="true"/> when the identifier may be used as a partition key.</returns>
    private static bool TryValidateInstallId(
        string? installId,
        int maxLength,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out IResult? problem)
    {
        problem = InstallIdentifier.IsUsable(installId, maxLength)
            ? null
            : AttributionProblem.Validation(InstallIdentifier.Rule(maxLength));

        return problem is null;
    }

    /// <summary>Turns a claim code failure into the problem document an SDK can branch on.</summary>
    /// <param name="status">Why the code could not be redeemed.</param>
    /// <returns>The problem document.</returns>
    /// <remarks>
    /// <c>can_reissue</c> is the member that matters to an integrator: an expired or unknown code
    /// means "show the interstitial again and let the user read a fresh one", while a consumed code
    /// means the attribution has already been made and asking for another would only produce a
    /// second failure.
    /// </remarks>
    private static IResult ClaimCodeProblem(ClaimCodeStatus status) => status switch
    {
        ClaimCodeStatus.Expired => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Expired,
            "The claim code has passed its time to live. Request a new one from the link page.",
            canReissue: true),

        ClaimCodeStatus.Consumed => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Consumed,
            "The claim code has already been redeemed once and cannot be used again.",
            canReissue: false),

        ClaimCodeStatus.Malformed => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Malformed,
            string.Create(
                CultureInfo.InvariantCulture,
                $"A claim code is {ClaimCode.Length} characters of the alphabet {ClaimCode.Alphabet}."),
            canReissue: true),

        ClaimCodeStatus.Disabled => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Disabled,
            "Claim codes are switched off for this deployment.",
            canReissue: false),

        ClaimCodeStatus.Valid => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Unknown,
            "The claim code could not be redeemed.",
            canReissue: true),

        _ => AttributionProblem.ClaimCodeInvalid(
            ProblemReasons.Unknown,
            "No such claim code was issued for this tenant, or it has expired.",
            canReissue: true),
    };

    /// <summary>Handles <c>POST /v1/resolve-link</c>.</summary>
    private static async Task<IResult> ResolveLinkAsync(
        HttpContext context,
        IAttributionStore store,
        IRoutingEngine routing,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        IOptionsMonitor<AttributionOptions> options,
        IOptionsMonitor<AttributionRateLimitOptions> limits,
        CancellationToken cancellationToken)
    {
        if (!context.TryGetSdkCaller(out SdkCaller caller))
        {
            metrics.Rejected("unauthenticated");
            return AttributionProblem.Unauthenticated();
        }

        AttributionOptions current = options.CurrentValue;

        BodyResult<ResolveLinkRequestDto> body = await ReadBodyAsync(
            context,
            current.MaxSmallRequestBytes,
            AttributionJsonContext.Default.ResolveLinkRequestDto,
            cancellationToken);

        if (body.Problem is { } problem)
        {
            return problem;
        }

        ResolveLinkRequestDto request = body.Value!;

        if (string.IsNullOrWhiteSpace(request.Url) || request.Url.Length > TargetUrlPolicy.MaxUrlLength)
        {
            return AttributionProblem.Validation("url is required and must not exceed the maximum URL length.");
        }

        // The network is charged first, as on resolve: install_id is the caller's choice, so the bucket below does not
        // bound a client that sends a new one with each call.
        string networkKey = limiters.KeyOf(caller.TenantId, context.Connection.RemoteIpAddress);

        using (RateLimitLease network = await limiters.AcquireLinkResolveFromNetworkAsync(networkKey, cancellationToken))
        {
            // Before the look-up and for each slug: a refusal only for the unknown ones would say which slugs exist.
            if (!network.IsAcquired || await limiters.IsSlugGuessingBlockedAsync(networkKey, cancellationToken))
            {
                return RefuseNetwork(AttributionRateLimiters.RetryAfter(network));
            }
        }

        // Every call is limited. With an installation the bucket is that installation's own (and not
        // the once-per-lifetime /v1/resolve budget); without one the SDK key, which is publishable,
        // identifies nobody, so the tenant and the caller's network are the partition. Otherwise this
        // endpoint would answer "does slug X exist" without limit and bypass the edge's 404 budget.
        bool hasInstall = !string.IsNullOrWhiteSpace(request.InstallId);

        if (hasInstall && !TryValidateInstallId(request.InstallId!, current.MaxInstallIdLength, out IResult? invalid))
        {
            return invalid;
        }

        using (RateLimitLease lease = hasInstall
                   ? await limiters.AcquireLinkResolveAsync(TenantInstallKey(caller.TenantId, request.InstallId!), cancellationToken)
                   : await limiters.AcquireAnonymousLinkResolveAsync(networkKey, cancellationToken))
        {
            if (!lease.IsAcquired)
            {
                metrics.Rejected("rate_limited");
                AttributionRateLimitOptions configured = limits.CurrentValue;

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(lease),
                    hasInstall
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"An installation may resolve {configured.LinkResolveTokensPerPeriod} direct opens per {configured.LinkResolvePeriodSeconds} seconds.")
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Without install_id a network may resolve {configured.LinkResolveAnonymousPerMinute} direct opens per minute; send install_id."));
            }
        }

        if (!LinkUrlParser.TryParse(request.Url, out ReportedLink reported))
        {
            return TypedResults.Json(
                new ResolveResponseDto
                {
                    Matched = false,
                    MatchType = MatchTypeNames.None,
                    Confidence = 0m,
                    ExpiresIn = 0,
                },
                AttributionJsonContext.Default.ResolveResponseDto);
        }

        (AttributedLink? link, bool mayTell) =
            await FindLinkAsync(reported, caller.TenantId, networkKey, store, limiters, cancellationToken);

        if (!mayTell)
        {
            return RefuseNetwork(retryAfter: null);
        }

        // A link the edge would answer 404 or 410 for - switched off, quarantined, not yet started,
        // expired - is answered exactly like one that does not exist. The operating system opens an
        // installed app without asking the edge, so this is the only place that rule can be applied
        // to a direct open.
        if (link is null)
        {
            return TypedResults.Json(
                new ResolveResponseDto
                {
                    Matched = false,
                    MatchType = MatchTypeNames.None,
                    Confidence = 0m,
                    ExpiresIn = 0,
                },
                AttributionJsonContext.Default.ResolveResponseDto);
        }

        string? deeplinkPath = link.DeeplinkPath;

        // A stored link always has a default rule, so an empty rule set is one that this release cannot read. The engine then
        // says that nothing matches, and the app opens nothing: the edge node answers 404 for such a link.
        if (link.RoutingRules is { } rules)
        {
            Platform platform = ParsePlatform(request.Platform);
            ClientContext client = ClientContext.Empty with
            {
                Platform = platform,
                DeviceClass = platform is Platform.Ios or Platform.Android ? DeviceClass.Phone : DeviceClass.Desktop,
                Channel = ClientChannel.NativeApp,
                AppVersion = request.AppVersion,
                ReceivedAt = DateTimeOffset.UtcNow,
            };

            // Only the destination is wanted here, and the destination never depends on consent: the
            // consent decision only decides whether a click identifier may be written into a store
            // referrer, and a direct open has no click. So the rules are evaluated under a decision
            // that permits nothing.
            RoutingDecision decision = routing.Evaluate(
                rules,
                client,
                ConsentDecision.Denied("direct_open_destination_only"),
                clickId: string.Empty);

            if (!OpensApp(decision, platform))
            {
                return TypedResults.Json(
                    new ResolveResponseDto
                    {
                        Matched = false,
                        MatchType = MatchTypeNames.None,
                        Confidence = 0m,
                        ExpiresIn = 0,
                    },
                    AttributionJsonContext.Default.ResolveResponseDto);
            }

            if (!string.IsNullOrWhiteSpace(decision.DeeplinkPath))
            {
                deeplinkPath = decision.DeeplinkPath;
            }
        }

        string? campaign = link.CampaignId is { } campaignId
            ? await store.FindCampaignNameAsync(campaignId, cancellationToken)
            : null;

        // Deliberately no event here. The SDK reports the open itself as a link_open through
        // /v1/events (that is what records the direct_open attribution, consent rules and all), and
        // recording it here as well would count every direct open twice.
        metrics.Decision(MatchTypeNames.DirectOpen, 1.00m);

        return TypedResults.Json(
            new ResolveResponseDto
            {
                Matched = true,
                MatchType = MatchTypeNames.DirectOpen,
                Confidence = 1.00m,
                ClickId = null,
                Link = new ResolveLinkDto
                {
                    Id = link.Id.ToString(CultureInfo.InvariantCulture),
                    DeeplinkPath = deeplinkPath,
                    Campaign = campaign,
                    Title = link.Title,
                },
                Params = link.Parameters,
                ExpiresIn = 0,
            },
            AttributionJsonContext.Default.ResolveResponseDto);

        IResult RefuseNetwork(TimeSpan? retryAfter)
        {
            metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

            return AttributionProblem.RateLimited(
                retryAfter ?? TimeSpan.FromMinutes(1),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"This network may resolve {limits.CurrentValue.LinkResolvePerNetworkPerMinute * AttributionRateLimiters.NetworksOf(networkKey)} direct opens per minute, and only a small part of them may have an unknown slug. Back off and retry."));
        }
    }

    /// <summary>Handles <c>POST /v1/login-hints</c>.</summary>
    internal static async Task<IResult> RecordLoginHintAsync(
        HttpContext context,
        IAttributionStore store,
        IClickIdCodec clickIds,
        IClickLookup clicks,
        LoginKeyHasher loginKeys,
        ILoginHintStore loginHints,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        TimeProvider timeProvider,
        IOptionsMonitor<AttributionOptions> options,
        IOptionsMonitor<AttributionRateLimitOptions> limits,
        CancellationToken cancellationToken)
    {
        if (!context.TryGetSdkCaller(out SdkCaller caller))
        {
            metrics.Rejected("unauthenticated");
            return AttributionProblem.Unauthenticated();
        }

        AttributionOptions current = options.CurrentValue;

        BodyResult<LoginHintRequestDto> body = await ReadBodyAsync(
            context,
            current.MaxSmallRequestBytes,
            AttributionJsonContext.Default.LoginHintRequestDto,
            cancellationToken);

        if (body.Problem is { } problem)
        {
            return problem;
        }

        LoginHintRequestDto request = body.Value!;

        if (string.IsNullOrWhiteSpace(request.LoginKey) || request.LoginKey.Length > LoginKeyHasher.MaxLoginKeyLength)
        {
            return AttributionProblem.Validation(string.Create(
                CultureInfo.InvariantCulture,
                $"login_key is required and must be at most {LoginKeyHasher.MaxLoginKeyLength} characters."));
        }

        bool hasClickId = !string.IsNullOrWhiteSpace(request.ClickId);
        bool hasUrl = !string.IsNullOrWhiteSpace(request.Url);

        if (!hasClickId && !hasUrl)
        {
            return AttributionProblem.Validation("Either click_id or url is required.");
        }

        if (hasClickId && request.ClickId!.Trim().Length > IssueClaimCode.MaxClickIdLength)
        {
            return AttributionProblem.Validation(
                string.Create(CultureInfo.InvariantCulture, $"click_id must be at most {IssueClaimCode.MaxClickIdLength} characters."));
        }

        if (hasUrl && request.Url!.Length > TargetUrlPolicy.MaxUrlLength)
        {
            return AttributionProblem.Validation("url must not exceed the maximum URL length.");
        }

        if (RoutingRuleValidator.ValidateDeeplinkPath(request.DeeplinkPath) is { } pathError)
        {
            return AttributionProblem.Validation(pathError);
        }

        string callerKey = limiters.KeyOf(caller.TenantId, context.Connection.RemoteIpAddress);

        using (RateLimitLease lease = await limiters.AcquireLoginHintAsync(callerKey, cancellationToken))
        {
            if (!lease.IsAcquired)
            {
                metrics.Rejected("rate_limited");
                AttributionRateLimitOptions configured = limits.CurrentValue;

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(lease),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Login hints are limited to {configured.LoginHintPermitLimit} requests per {configured.LoginHintWindowSeconds} seconds."));
            }
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        ConsentSignal? signal = request.Consent is { } consent
            ? new ConsentSignal
            {
                Analytics = consent.Analytics,
                Attribution = consent.Attribution,
                Timestamp = consent.Ts,
                Source = "sdk",
            }
            : null;

        ConsentMode tenantMode = await store.GetTenantConsentModeAsync(caller.TenantId, cancellationToken);
        ConsentDecision decision = ConsentGate.Evaluate(tenantMode, domainOverride: null, signal);

        if (!decision.AllowClickIdLinking)
        {
            return TypedResults.Json(
                new LoginHintResponseDto { Accepted = false },
                AttributionJsonContext.Default.LoginHintResponseDto,
                statusCode: StatusCodes.Status202Accepted);
        }

        string resolvedClickId;
        long? linkId = null;
        string? callerDeeplinkPath = string.IsNullOrWhiteSpace(request.DeeplinkPath) ? null : request.DeeplinkPath;
        string? deeplinkPath = callerDeeplinkPath;
        DateTimeOffset occurredAt = now;
        bool useUrlFallback = !hasClickId;

        if (hasClickId)
        {
            string trimmedClickId = request.ClickId!.Trim();
            bool validClickId = clickIds.TryDecode(trimmedClickId, out DateTimeOffset clickAt, out _)
                && clickAt >= now.AddHours(-current.LoginWindowHours)
                && clickAt <= now.AddMinutes(5);

            if (!validClickId)
            {
                if (!hasUrl)
                {
                    return clickIds.TryDecode(trimmedClickId, out _, out _)
                        ? AttributionProblem.Validation("click_id is outside the login attribution window.")
                        : AttributionProblem.Validation("click_id is invalid or tampered.");
                }

                useUrlFallback = true;
                resolvedClickId = string.Empty;
            }
            else
            {
                resolvedClickId = trimmedClickId;
                occurredAt = clickAt;

                ClickRecord? click = await clicks.FindByClickIdAsync(
                    trimmedClickId,
                    clickAt.AddMinutes(-1),
                    clickAt.AddMinutes(1),
                    cancellationToken);

                if (click is not null)
                {
                    if (click.TenantId != caller.TenantId)
                    {
                        return KyberwareProblem.NotFound("Click not found.");
                    }

                    // A quarantined or deleted link is not found. The strictest domain of the tenant decides then,
                    // as for a click that is not stored yet.
                    AttributedLink? clickedLink = await store.FindLinkAsync(click.LinkId, cancellationToken);
                    ConsentMode? clickedDomain = clickedLink is null
                        ? await store.GetStrictestDomainConsentModeAsync(caller.TenantId, cancellationToken)
                        : clickedLink.DomainConsentMode;

                    if (!ConsentGate.Evaluate(tenantMode, clickedDomain, signal).AllowClickIdLinking)
                    {
                        return TypedResults.Json(
                            new LoginHintResponseDto { Accepted = false },
                            AttributionJsonContext.Default.LoginHintResponseDto,
                            statusCode: StatusCodes.Status202Accepted);
                    }

                    linkId = click.LinkId;
                    occurredAt = click.OccurredAt;
                    // Server-recorded click paths always take precedence over caller input.
                    deeplinkPath = !string.IsNullOrWhiteSpace(click.DeeplinkPath) ? click.DeeplinkPath : callerDeeplinkPath;
                }
                else if (hasUrl)
                {
                    useUrlFallback = true;
                }
                else
                {
                    // The click row is not stored yet and no url names its link, so the domain is
                    // unknown. If any domain of this tenant could forbid the linkage, fail closed.
                    ConsentMode? strictestDomain = await store.GetStrictestDomainConsentModeAsync(
                        caller.TenantId,
                        cancellationToken);

                    if (!ConsentGate.Evaluate(tenantMode, strictestDomain, signal).AllowClickIdLinking)
                    {
                        return TypedResults.Json(
                            new LoginHintResponseDto { Accepted = false },
                            AttributionJsonContext.Default.LoginHintResponseDto,
                            statusCode: StatusCodes.Status202Accepted);
                    }
                }
            }
        }
        else
        {
            resolvedClickId = string.Empty;
        }

        if (useUrlFallback)
        {
            if (!LinkUrlParser.TryParse(request.Url!, out ReportedLink reported))
            {
                return AttributionProblem.Validation("url is not a valid short link URL.");
            }

            // Before the look-up and for each slug, as on resolve-link: a refusal only for the unknown ones would say which exist.
            if (await limiters.IsSlugGuessingBlockedAsync(callerKey, cancellationToken))
            {
                return RefuseGuesses();
            }

            (AttributedLink? link, bool mayTell) =
                await FindLinkAsync(reported, caller.TenantId, callerKey, store, limiters, cancellationToken);

            if (!mayTell)
            {
                return RefuseGuesses();
            }

            if (link is null)
            {
                return KyberwareProblem.NotFound("Link not found.");
            }

            if (!ConsentGate.Evaluate(tenantMode, link.DomainConsentMode, signal).AllowClickIdLinking)
            {
                return TypedResults.Json(
                    new LoginHintResponseDto { Accepted = false },
                    AttributionJsonContext.Default.LoginHintResponseDto,
                    statusCode: StatusCodes.Status202Accepted);
            }

            if (string.IsNullOrEmpty(resolvedClickId))
            {
                resolvedClickId = string.Concat("lh_", Guid.CreateVersion7(now).ToString("N"));
            }

            linkId = link.Id;
            deeplinkPath = !string.IsNullOrWhiteSpace(link.DeeplinkPath) ? link.DeeplinkPath : callerDeeplinkPath;
        }

        DateTimeOffset expiresAt = now.AddHours(current.LoginWindowHours);
        ClickLoginHint hint = new()
        {
            Id = Guid.CreateVersion7(now),
            TenantId = caller.TenantId,
            LoginKeyHash = loginKeys.Hash(request.LoginKey),
            ClickId = resolvedClickId,
            LinkId = linkId,
            DeeplinkPath = deeplinkPath,
            OccurredAt = occurredAt,
            ExpiresAt = expiresAt,
        };

        await loginHints.RecordAsync(hint, cancellationToken);

        return TypedResults.Json(
            new LoginHintResponseDto { Accepted = true, ExpiresAt = expiresAt },
            AttributionJsonContext.Default.LoginHintResponseDto,
            statusCode: StatusCodes.Status202Accepted);

        IResult RefuseGuesses()
        {
            metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

            return AttributionProblem.RateLimited(
                TimeSpan.FromMinutes(1),
                "This network named too many short links that do not exist or are not active. Back off and retry.");
        }
    }

    private static string TenantInstallKey(Guid tenantId, string installId) =>
        string.Concat(tenantId.ToString("N"), ":", installId);

    /// <summary>Finds the short link of the tenant that a client names, and charges a slug that the client must not know.</summary>
    /// <param name="reported">The host and the slug.</param>
    /// <param name="tenantId">The tenant of the SDK key.</param>
    /// <param name="networkKey">The caller network (<see cref="AttributionRateLimiters.KeyOf"/>).</param>
    /// <param name="store">Has the domains and the links.</param>
    /// <param name="limiters">Has the budget for unknown slugs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The link, or <see langword="null"/> when none is servable. When the budget is spent, the client must not see which.</returns>
    /// <remarks>
    /// A host that is no active domain of the tenant costs nothing: the answer is the same for each of its slugs.
    /// </remarks>
    private static async Task<(AttributedLink? Link, bool MayTell)> FindLinkAsync(
        ReportedLink reported,
        Guid tenantId,
        string networkKey,
        IAttributionStore store,
        AttributionRateLimiters limiters,
        CancellationToken cancellationToken)
    {
        OwnDomain? domain = await store.FindDomainAsync(tenantId, reported.Host, cancellationToken);
        AttributedLink? found = domain is null
            ? null
            : await store.FindLinkByHostAndSlugAsync(reported.Host, reported.Slug, cancellationToken);
        bool mayTell = domain is not { IsActive: true }
            || await limiters.MayTellAsync(networkKey, reported, found, tenantId, cancellationToken);

        return (found?.IsKnownTo(tenantId) == true ? found : null, mayTell);
    }

    /// <summary>Whether the rule that matched a direct open is one that opens the app.</summary>
    /// <param name="decision">The decision for the app that asks.</param>
    /// <param name="platform">The platform of the app.</param>
    /// <returns><see langword="true"/> when the app gets the deep link.</returns>
    /// <remarks>
    /// The interstitial mode decides how a browser is answered. The app that asks here is installed, so an
    /// <c>app_or_store</c> rule with <c>interstitial: never</c>, which sends a browser straight to the
    /// store, opens it too.
    /// </remarks>
    internal static bool OpensApp(RoutingDecision decision, Platform platform) =>
        decision.Kind is DecisionKind.AppDirect or DecisionKind.Interstitial
        || (decision.Kind == DecisionKind.Store
            && decision.Action == RoutingActionKind.AppOrStore
            && platform is Platform.Ios or Platform.Android);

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
}
