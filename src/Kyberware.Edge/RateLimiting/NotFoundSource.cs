using Kyberware.Edge.Resolution;

using Microsoft.Extensions.Primitives;

namespace Kyberware.Edge.RateLimiting;

/// <summary>
/// Whose requests for slugs that do not exist count together: one address, on one host, for one kind of request.
/// </summary>
/// <param name="Network">The <c>/24</c> or <c>/48</c> of the address, from <see cref="EdgeRateLimitPartitions.NetworkKey"/>.</param>
/// <param name="Address">
/// The address, from <see cref="EdgeRateLimitPartitions.AddressKey"/>, or an empty text for the whole network.
/// </param>
/// <param name="Host">The normalized host of the request.</param>
/// <param name="Kind">What the browser says about the request. Each kind has a budget and a ban of its own.</param>
/// <remarks>
/// A page of somebody else can make the browser of its visitor send any number of requests, and a current browser marks each
/// of them. They do not count as <see cref="NotFoundKind.Opened"/>, so the visitor can still open the short links. Only a
/// request that the page sends because of an action of the visitor, for example a click, counts for them. A client that is no
/// browser can send any value or none, and it only gets one budget for each kind.
/// </remarks>
public readonly record struct NotFoundSource(string Network, string Address, string Host, NotFoundKind Kind)
{
    /// <summary>All addresses of the network, on the same host and for the same kind of request.</summary>
    internal NotFoundSource WholeNetwork => this with { Address = string.Empty };

    /// <summary>Whether this is a whole network, and not one address.</summary>
    internal bool IsWholeNetwork => string.IsNullOrEmpty(Address);

    /// <summary>Reads the source of a request.</summary>
    /// <param name="context">The request.</param>
    /// <param name="network">The network of the client.</param>
    /// <param name="source">The source.</param>
    /// <returns><see langword="false"/> when the request names no usable host.</returns>
    internal static bool TryRead(HttpContext context, string network, out NotFoundSource source)
    {
        if (!HostNormalizer.TryNormalize(context.Request.Host.Host, out string host))
        {
            source = default;
            return false;
        }

        source = new NotFoundSource(
            network,
            EdgeRateLimitPartitions.AddressKey(context.Connection.RemoteIpAddress),
            host,
            KindOf(context.Request.Headers));

        return true;
    }

    private static NotFoundKind KindOf(IHeaderDictionary headers)
    {
        StringValues destination = headers[ClientRequestFactory.SecFetchDestHeader];

        // A prefetch has the destination of a page too.
        if ((destination.Count > 0 && !Is(destination, "document")) || headers.ContainsKey(ClientRequestFactory.SecPurposeHeader))
        {
            return NotFoundKind.Part;
        }

        // A browser sends "none" for an address that somebody typed.
        StringValues site = headers[ClientRequestFactory.SecFetchSiteHeader];

        return (Is(site, "cross-site") || Is(site, "same-site")) && !Is(headers[ClientRequestFactory.SecFetchUserHeader], "?1")
            ? NotFoundKind.Script
            : NotFoundKind.Opened;
    }

    private static bool Is(StringValues header, string value) =>
        header.Count > 0 && string.Equals(header[0], value, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a browser says about a request for a slug that does not exist.</summary>
public enum NotFoundKind
{
    /// <summary>Somebody opened the address, or the client says nothing about it.</summary>
    Opened = 0,

    /// <summary>
    /// A page on another host opened the address without an action of its visitor (no <c>Sec-Fetch-User</c>). Some pages
    /// redirect to a short link in this way, so an image cannot use up their budget.
    /// </summary>
    Script = 1,

    /// <summary>The request is for an image, a frame or another part of a page, or nobody has opened the link yet (<c>Sec-Purpose</c>).</summary>
    Part = 2,
}
