using System.Globalization;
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
            .WithSummary("Recovers the click context of a fresh installation.")
            .WithDescription(
                "Called once on the first launch after an install. Answers with the strategy that "
                + "produced the match and how much to trust it; an unmatched install is a 200 with "
                + "matched=false, not an error. Limited to five calls an hour per install_id, and to "
                + "600 calls a minute per tenant and caller network (/24 or /48) by default "
                + "(Kyberware:RateLimits:ResolvePerNetworkPerMinute, 0 = off). The network limit "
                + "applies only to public caller addresses. A server that relays SDK calls from one "
                + "address shares that budget across all its users and has to raise or switch off the "
                + "limit. Either refusal is a 429 with Retry-After. Only a request with the attribution "
                + "consent gets a match, and only under the consent mode full of the tenant and of the domain "
                + "of the link. Each other request gets matched=false. If a match is stored, it stays "
                + "stored, and expires_in is not zero. Under the consent mode off, nothing is read or "
                + "stored, and the answer is matched=false with a non-zero expires_in.")
            .Accepts<ResolveRequestDto>("application/json")
            .Produces<ResolveResponseDto>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/resolve-link", ResolveLinkAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("ResolveLinkContext")
            .WithSummary("Resolves the destination context of a short link opened directly by an installed app.")
            .WithDescription(
                "Called when an installed application is opened via a Universal Link or App Link. "
                + "Accepts the short URL delivered by the operating system, looks up the link, "
                + "evaluates routing rules for the platform, and answers with the target deeplink_path "
                + "and link parameters. It records nothing: the SDK reports the open as a link_open "
                + "event through /v1/events. Two limits apply: a bucket per install_id (60 calls, refilled at 30 a "
                + "minute; without an install_id, 30 calls a minute per caller network), and 600 calls a minute per "
                + "tenant and caller network (/24 or /48) by default "
                + "(Kyberware:RateLimits:LinkResolvePerNetworkPerMinute, 0 = off). For each 30 calls of this limit, a "
                + "network can name one slug that does not exist (20 for 600). The same slug counts once, and the link_open "
                + "events of /v1/events count too. After these, each call of the network is refused until the minute is "
                + "over. The network limit applies only to public caller addresses. A server that relays SDK calls from one "
                + "address shares it across all its users and has to raise it. With 0, each person who has an SDK key can "
                + "test any number of slugs. Each refusal is a 429 with Retry-After.")
            .Accepts<ResolveLinkRequestDto>("application/json")
            .Produces<ResolveResponseDto>(StatusCodes.Status200OK, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/events", RecordAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("RecordSdkEvents")
            .WithSummary("Records a batch of client events, link opens included.")
            .WithDescription(
                "Batched, at most 100 events per request. The link_open event is what makes a "
                + "direct open through a verified Universal or App Link measurable at all: the "
                + "operating system opens the application without any request reaching the engine, "
                + "so without this report the most successful campaigns are the most under-counted. "
                + "A link_open whose URL resolves to one of the caller's links "
                + "creates a direct_open attribution with confidence 1.00. Each event counts against "
                + "two limits: a bucket per install_id (120 events, refilled at 60 a minute), and "
                + "6,000 events a minute per tenant and caller network (/24 or /48) by default "
                + "(Kyberware:RateLimits:EventsPerNetworkPerMinute, 0 = off). The network limit "
                + "applies only to public caller addresses. A server that relays SDK calls from one "
                + "address shares that budget across all its users and has to raise or switch off the "
                + "limit. Either refusal is a 429 with Retry-After. Under the consent mode off, nothing "
                + "is stored, and each event counts as rejected. A link_open with a URL on a domain of the tenant whose "
                + "own consent mode is off is rejected too, whatever the path is. An event with the character U+0000 in "
                + "its name or its properties is rejected, and so is an event with half of a character (one UTF-16 "
                + "surrogate) in a text. A link_open whose slug does not exist counts for the limit of /v1/resolve-link. "
                + "When a network has named too many of them, a link_open of this network makes no attribution until the "
                + "minute is over, so the reports do not count this open. The event is stored as usual, and the answer does "
                + "not change.")
            .Accepts<EventBatchDto>("application/json")
            .Produces<EventBatchAcceptedDto>(StatusCodes.Status202Accepted, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        sdk.MapPost("/login-hints", RecordLoginHintAsync)
            .RequireAuthorization(KyberwarePolicies.SdkIngest)
            .WithName("RecordLoginHint")
            .WithSummary("Registers an indexed O(1) S2 login reconciliation hint.")
            .WithDescription(
                "Binds a keyed account identifier from a signed-in web visit to a click identifier "
                + "or short link URL when attribution consent is active, allowing S2 login attribution "
                + "to resolve in O(1) without scanning click partitions.")
            .Accepts<LoginHintRequestDto>("application/json")
            .Produces<LoginHintResponseDto>(StatusCodes.Status202Accepted, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // The handler has a limit of its own for each tenant (Kyberware:RateLimits:ClaimCodeIssuePermitLimit). A policy of
        // the middleware would be a second, lower limit for an operator that raised it.
        app.MapPost("/api/v1/claim-codes", IssueClaimCodeAsync)
            .WithTags("Claim codes")
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .DisableRateLimiting()
            .WithMetadata(new RequestSizeLimitAttribute(MaxClaimCodeRequestBytes))
            .WithName("IssueClaimCode")
            .WithSummary("Exchanges a click identifier for a claim code, for a page of your own server.")
            .WithDescription(
                "For a server that shows the code on a page of its own; the edge issues the codes of its "
                + "interstitial itself. The click identifier is the dl_cid parameter of a visitor who gave "
                + "the attribution consent. It is exchanged for a short lived, single use code the user "
                + "can read off the screen and type into the application. Only the keyed hash of the code "
                + "is stored; the plaintext exists in this response and nowhere else. Thus the route has no "
                + "Idempotency-Key: a repeated request gives a new code. The code belongs to "
                + "the link of the stored click; link_id counts only while the click is not stored. "
                + "A text that is no click identifier of this installation is refused with 400. A click of another "
                + "tenant gives 404, and so does a link_id that your tenant does not have, also when the click is stored. "
                + "Without the consent mode full, of the tenant and of the domain of the link, the answer "
                + "is a 400 with the reason consent_mode. When no link is found, the strictest consent mode "
                + "among the domains of the tenant decides. The edge stores a click shortly after the redirect, "
                + "normally in less than a second, and a click that is not stored yet gets a code. If your domains have "
                + "different consent modes, send link_id, or call the route again after a second.")
            .Produces<ClaimCodeResponse>(StatusCodes.Status201Created, "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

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
            current.MaxRequestBytes,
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
        if (AttributionRateLimiters.LimitsNetworkOf(context.Connection.RemoteIpAddress))
        {
            using RateLimitLease network = await limiters.AcquireResolveFromNetworkAsync(
                CallerNetworkKey(caller, context),
                cancellationToken);

            if (!network.IsAcquired)
            {
                metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(network),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"This network may resolve {limits.CurrentValue.ResolvePerNetworkPerMinute} installations per minute. Back off and retry."));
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
                    $"An installation may resolve {configured.ResolvePermitLimit} times per {configured.ResolveWindowMinutes} minutes; a correct SDK calls this endpoint once in the lifetime of an installation."));
        }

        // The limit above is keyed on install_id, which the caller chooses: it bounds a correct SDK,
        // not somebody guessing six-letter codes with a fresh install_id per guess. Guessing is
        // bounded by where it comes from instead, and only wrong codes are charged.
        string guesserKey = CallerNetworkKey(caller, context);

        bool presentsClaimCode = !string.IsNullOrWhiteSpace(request.ClaimCode);

        if (presentsClaimCode && await limiters.IsClaimCodeGuessingBlockedAsync(guesserKey, cancellationToken))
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
                await limiters.RegisterClaimCodeFailureAsync(guesserKey, cancellationToken);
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
    /// <param name="limits">The configured rate limits, which bound the batch size.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>202 with the accepted and rejected counts, or a problem document.</returns>
    private static async Task<IResult> RecordAsync(
        HttpContext context,
        RecordEvents events,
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

        BodyResult<EventBatchDto> body = await ReadBodyAsync(
            context,
            current.MaxRequestBytes,
            EventConverter.Batch,
            cancellationToken);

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

        AttributionRateLimitOptions configured = limits.CurrentValue;

        if (batch.Events.Count > configured.EventsBurstLimit)
        {
            // A batch larger than the bucket can ever hold could never be leased, so it is refused
            // here with an answer the SDK can act on rather than being handed to a limiter that
            // would throw.
            metrics.Rejected("rate_limited");

            return AttributionProblem.RateLimited(
                TimeSpan.FromSeconds(configured.EventsPeriodSeconds),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A batch may carry at most {configured.EventsBurstLimit} events for this deployment; split it and retry."));
        }

        // The caller's network first, for the same reason as on resolve: install_id is the caller's
        // choice, so the bucket below does not bound a client that sends a new one with every batch.
        string? limitedNetwork = AttributionRateLimiters.LimitsNetworkOf(context.Connection.RemoteIpAddress)
            ? CallerNetworkKey(caller, context)
            : null;

        if (limitedNetwork is not null)
        {
            using RateLimitLease network = await limiters.AcquireEventsFromNetworkAsync(
                limitedNetwork,
                batch.Events.Count,
                cancellationToken);

            if (!network.IsAcquired)
            {
                metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);

                return AttributionProblem.RateLimited(
                    AttributionRateLimiters.RetryAfter(network),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"This network may send {configured.EventsPerNetworkPerMinute} events per minute. Back off exponentially and retry."));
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

        EventBatchOutcome outcome = await events.ExecuteAsync(batch, caller, limitedNetwork, cancellationToken);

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
                "disabled",
                "Claim codes are switched off for this deployment (Kyberware:Attribution:ClaimCode:Enabled).",
                canReissue: false);
        }

        if (string.IsNullOrWhiteSpace(request.ClickId) || request.ClickId.Length > 128)
        {
            return KyberwareProblem.Validation("click_id", "A click identifier of at most 128 characters is required.");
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
                "consent_mode",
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
        CancellationToken cancellationToken)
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
            T? value = await JsonSerializer.DeserializeAsync(
                context.Request.Body,
                typeInfo,
                cancellationToken);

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
        catch (BadHttpRequestException)
        {
            return new BodyResult<T>(default, AttributionProblem.PayloadTooLarge(maxBytes));
        }
    }

    /// <summary>The partition key of the per-network SDK limits: the tenant and the caller's network.</summary>
    /// <param name="caller">The authenticated SDK caller.</param>
    /// <param name="context">The request.</param>
    /// <returns>The tenant identifier and the caller's <c>/24</c> or <c>/48</c>, or <c>unknown</c>.</returns>
    private static string CallerNetworkKey(SdkCaller caller, HttpContext context) =>
        string.Concat(
            caller.TenantId.ToString("N", CultureInfo.InvariantCulture),
            "|",
            KyberwareKeyCredentialReader.AddressPrefix(context.Connection.RemoteIpAddress) ?? "unknown");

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
            "expired",
            "The claim code has passed its time to live. Request a new one from the link page.",
            canReissue: true),

        ClaimCodeStatus.Consumed => AttributionProblem.ClaimCodeInvalid(
            "consumed",
            "The claim code has already been redeemed once and cannot be used again.",
            canReissue: false),

        ClaimCodeStatus.Malformed => AttributionProblem.ClaimCodeInvalid(
            "malformed",
            string.Create(
                CultureInfo.InvariantCulture,
                $"A claim code is {ClaimCode.Length} characters of the alphabet {ClaimCode.Alphabet}."),
            canReissue: true),

        ClaimCodeStatus.Disabled => AttributionProblem.ClaimCodeInvalid(
            "disabled",
            "Claim codes are switched off for this deployment.",
            canReissue: false),

        ClaimCodeStatus.Valid => AttributionProblem.ClaimCodeInvalid(
            "unknown",
            "The claim code could not be redeemed.",
            canReissue: true),

        _ => AttributionProblem.ClaimCodeInvalid(
            "unknown",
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
            current.MaxRequestBytes,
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
        bool limitsNetwork = AttributionRateLimiters.LimitsNetworkOf(context.Connection.RemoteIpAddress);
        string networkKey = CallerNetworkKey(caller, context);

        if (limitsNetwork)
        {
            using RateLimitLease network = await limiters.AcquireLinkResolveFromNetworkAsync(networkKey, cancellationToken);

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

        OwnDomain? domain = await store.FindDomainAsync(caller.TenantId, reported.Host, cancellationToken);
        AttributedLink? found = domain is null
            ? null
            : await store.FindLinkByHostAndSlugAsync(reported.Host, reported.Slug, cancellationToken);

        // Only a slug that names nothing is a guess. A link that expired has an audience, and a domain that is switched
        // off gives the same answer for each slug. The budget is asked for once more, again for each slug.
        if (limitsNetwork
            && domain is { IsActive: true }
            && !await limiters.MayTellAsync(networkKey, reported, exists: found is not null, cancellationToken))
        {
            return RefuseNetwork(retryAfter: null);
        }

        AttributedLink? link = found is { IsServable: true } && found.TenantId == caller.TenantId ? found : null;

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
                    $"This network may resolve {limits.CurrentValue.LinkResolvePerNetworkPerMinute} direct opens per minute, and only a small part of them may have an unknown slug. Back off and retry."));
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
            current.MaxRequestBytes,
            AttributionJsonContext.Default.LoginHintRequestDto,
            cancellationToken);

        if (body.Problem is { } problem)
        {
            return problem;
        }

        LoginHintRequestDto request = body.Value!;

        if (string.IsNullOrWhiteSpace(request.LoginKey) || request.LoginKey.Length > 256)
        {
            return AttributionProblem.Validation("login_key is required and must be at most 256 characters.");
        }

        bool hasClickId = !string.IsNullOrWhiteSpace(request.ClickId);
        bool hasUrl = !string.IsNullOrWhiteSpace(request.Url);

        if (!hasClickId && !hasUrl)
        {
            return AttributionProblem.Validation("Either click_id or url is required.");
        }

        if (hasClickId && request.ClickId!.Trim().Length > 128)
        {
            return AttributionProblem.Validation("click_id must be at most 128 characters.");
        }

        if (hasUrl && request.Url!.Length > TargetUrlPolicy.MaxUrlLength)
        {
            return AttributionProblem.Validation("url must not exceed the maximum URL length.");
        }

        if (RoutingRuleValidator.ValidateDeeplinkPath(request.DeeplinkPath) is { } pathError)
        {
            return AttributionProblem.Validation(pathError);
        }

        string callerKey = CallerNetworkKey(caller, context);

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

            AttributedLink? link = await FindOwnedLinkByUrlAsync(
                reported,
                caller.TenantId,
                store,
                cancellationToken);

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
    }

    private static string TenantInstallKey(Guid tenantId, string installId) =>
        string.Concat(tenantId.ToString("N"), ":", installId);

    private static async Task<AttributedLink?> FindOwnedLinkByUrlAsync(
        ReportedLink reported,
        Guid tenantId,
        IAttributionStore store,
        CancellationToken cancellationToken)
    {
        AttributedLink? link = await store.FindLinkByHostAndSlugAsync(
            reported.Host,
            reported.Slug,
            cancellationToken);

        return link is not null && link.TenantId == tenantId && link.IsServable ? link : null;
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
