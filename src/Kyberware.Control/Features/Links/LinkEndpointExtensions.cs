using System.ComponentModel;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Links;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps the link management routes.
/// </summary>
/// <remarks>
/// <para>
/// Every route carries an authorization policy and a rate limit policy by name. That is not
/// ceremony: the authorization fallback denies anything without one, and the rate limiter's global
/// limiter treats an unclassified API route as suspect, so forgetting either is a failure that shows
/// up immediately rather than a hole that shows up later.
/// </para>
/// </remarks>
public static class LinkEndpointExtensions
{
    /// <summary>The conflict of a change with another change. A key repeats its first answer, also a refusal.</summary>
    private const string ChangedMeanwhile =
        "When another request changes the short link at the same time, the answer is `409` with the type `write-conflict`. "
        + "This request then changed nothing, and you can send it again with a new `Idempotency-Key`.";

    /// <summary>Maps <c>/api/v1/links</c> and everything beneath it.</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static IEndpointRouteBuilder MapLinks(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder links = app.MapGroup("/api/v1/links").WithTags("Links");

        MapCollectionRoutes(links);
        MapItemRoutes(links);

        return app;
    }

    /// <summary>Maps the routes that act on the collection as a whole.</summary>
    /// <param name="links">The link route group.</param>
    private static void MapCollectionRoutes(RouteGroupBuilder links)
    {
        links.MapGet("/", ListLinks.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListLinks")
            .WithSummary("Lists the short links, newest first.")
            .WithDescription("The list has the short links that agree with each filter of the request.")
            .WithPaging(LinkRepository.Order)
            .Produces<PagedResponse<LinkResponse>>();

        links.MapPost("/", CreateLink.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.LinkCreate)
            .WithIdempotency()
            .WithName("CreateLink")
            .WithSummary("Creates a short link.")
            .WithDescription(
                "The control plane checks the target URL, and it refuses routing rules without a default rule. Without "
                + "`slug`, the short link gets a slug of 8 characters. With `campaign_id`, it gets the values of the campaign "
                + "that the request does not have.")
            .Produces<LinkResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        links.MapPost("/bulk", BulkCreateLinks.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Bulk)
            .WithName("BulkCreateLinks")
            .WithSummary("Creates many short links in one request.")
            .WithDescription(
                "Each line of the body is one JSON object: `link` is the body of `POST /api/v1/links`, and `ref` is a value "
                + "of your own. The answer has one line for each row, in the same order, as soon as the row is processed. A "
                + "row that fails does not stop the import. A tenant can run two imports at the same time "
                + "(`Kyberware:RateLimits:BulkConcurrentBatches`), and an import has at most 10,000 rows "
                + "(`Kyberware:Control:BulkMaxRows`). "
                + string.Create(CultureInfo.InvariantCulture, $"A line has at most {BulkCreateLinks.MaxLineLength:N0} characters.\n\n")
                + "An import with more rows or with a larger body ends at the limit. The last line of the answer then has the error "
                + "`payload-too-large` and no `ref`. The short links of the rows before it exist, and you can send the other rows in "
                + "a new import. If the `Content-Length` is above the limit, the answer is `413`, and no short link exists.\n\n"
                + "Through a proxy, send a `Content-Length` or use HTTP/2. Without them, some proxies, for example Caddy, end a large "
                + "import soon after the first line of the answer.\n\n"
                + "A repeated request with the same `Idempotency-Key` imports nothing. Its answer is the summary of the first "
                + "import, as `application/json`. The control plane does not compare the rows, so use a new key for each import.")
            // The handler itself reserves the key, because the filter would keep the whole body in memory.
            .WithMetadata(new IdempotencyMetadata(IdempotentReplay.StoredResponse))
            .WithMetadata(new RequestSizeLimitAttribute(BulkCreateLinks.MaxBodyBytes))
            .Accepts<BulkLinkItem>(BulkCreateLinks.ContentType)
            .Produces<BulkLinkResult>(StatusCodes.Status200OK, BulkCreateLinks.ContentType)
            .Produces<BulkImportSummary>(StatusCodes.Status200OK, "application/json");
    }

    /// <summary>Maps the routes that act on one link.</summary>
    /// <param name="links">The link route group.</param>
    private static void MapItemRoutes(RouteGroupBuilder links)
    {
        links.MapGet("/{id}", ListLinks.GetAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("GetLink")
            .WithSummary("Reads one short link.")
            .WithDescription("It finds a quarantined short link too: `quarantined_at` has the time.")
            .Produces<LinkResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        links.MapPatch("/{id}", UpdateLink.HandleAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("UpdateLink")
            .WithSummary("Changes a short link.")
            .WithDescription(
                "An absent member does not change, `null` clears the member, and another value replaces it. A list or an "
                + "object is replaced as a whole. Each change makes a new version. A quarantined short link cannot change: "
                + "the answer is `409` with the type `link-quarantined`. "
                + ChangedMeanwhile)
            .Produces<LinkResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        links.MapPost("/{id}/archive", UpdateLink.ArchiveAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("ArchiveLink")
            .WithSummary("Switches a short link off.")
            .WithDescription(
                "The short link answers `404`, and it keeps its slug and its versions. To switch it on again, send "
                + "`is_active: true` in a `PATCH`. A quarantined short link cannot be archived: the answer is `409` with the "
                + "type `link-quarantined`. "
                + ChangedMeanwhile)
            .Produces<LinkResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        links.MapDelete("/{id}", UpdateLink.DeleteAsync)
            .RequireAuthorization(KyberwarePolicies.LinksWrite)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Write)
            .WithIdempotency()
            .WithName("DeleteLink")
            .WithSummary("Deletes a short link and its versions.")
            .WithDescription(
                "Use it for a short link that somebody created by mistake. A short link with an abuse report that is not "
                + "`rejected` or `resolved` cannot be deleted: the answer is `409` with the type `write-conflict`. A "
                + "quarantined short link cannot be deleted either: the answer is `409` with the type `link-quarantined`.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        links.MapGet("/{id}/versions", ListLinks.GetVersionsAsync)
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("ListLinkVersions")
            .WithSummary("Lists the versions of a short link, newest first.")
            .WithDescription(
                "`snapshot` is the short link as it was at this version, with the members of `GET /api/v1/links/{id}`. So "
                + "you can send a value back, for example the routing rules from before a mistake. The host and the two URLs "
                + "with it are the ones of today. `snapshot` is absent when the control plane cannot read one of the stored "
                + "values, for example a routing rule with an action that only a later release knows.")
            .WithPaging(LinkRepository.RevisionOrder)
            .Produces<PagedResponse<LinkVersionResponse>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        links.MapPost(
                "/{id}/simulate",
                static (
                    [Description("The identifier of the short link. It is a text, because the number has 64 bits.")] string id,
                    [Description("The client of the simulation.")] SimulateRequest request,
                    LinkRepository linkStore,
                    DomainRepository domainStore,
                    IRoutingEngine engine,
                    [FromServices] IClientClassifier? classifier,
                    TimeProvider timeProvider,
                    CancellationToken cancellationToken) => SimulateLink.HandleAsync(
                        id,
                        request,
                        linkStore,
                        domainStore,
                        engine,
                        classifier,
                        timeProvider,
                        cancellationToken))
            .RequireAuthorization(KyberwarePolicies.LinksRead)
            .RequireRateLimiting(KyberwareRateLimitPolicies.Read)
            .WithName("SimulateLink")
            .WithSummary("Says what the routing rules of a short link choose for a client, without a click event.")
            .WithDescription(
                "The control plane uses the engine of the edge node, as if the short link worked: it does not look at "
                + "`is_active`, `starts_at`, `expires_at`, or a quarantine of the short link, or at `is_active` of its domain. "
                + "A crawler gets the preview page from the edge node, whatever the rules choose for the channel `crawler`.\n\n"
                + "`trace` says for each routing rule why it matched, or why it did not. The simulation stores nothing. Its "
                + "visitor gives each consent, and `consent_mode` is the consent mode that is in force for this visitor.")
            .Produces<SimulateResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
