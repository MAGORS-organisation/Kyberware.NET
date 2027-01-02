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
/// <param name="IsNavigation">
/// Whether somebody opened the address. It is <see langword="false"/> when the browser says that the request is for an
/// image, a frame or another part of a page, or that nobody has opened the link yet. The page can be one of somebody else.
/// </param>
/// <remarks>
/// A page can make the browser of its visitor send many such requests, and a current browser marks each of them. A prefetch
/// has the destination <c>document</c> too, so <c>Sec-Purpose</c> counts as well. These requests have a budget and a ban of
/// their own, and such a page does not take the short links away from its visitors. A client that is no browser can send any
/// value or none. With both, it only gets two budgets.
/// </remarks>
public readonly record struct NotFoundSource(string Network, string Address, string Host, bool IsNavigation)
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

        IHeaderDictionary headers = context.Request.Headers;
        StringValues destination = headers[ClientRequestFactory.SecFetchDestHeader];

        source = new NotFoundSource(
            network,
            EdgeRateLimitPartitions.AddressKey(context.Connection.RemoteIpAddress),
            host,
            (destination.Count == 0 || string.Equals(destination[0], "document", StringComparison.OrdinalIgnoreCase))
                && !headers.ContainsKey(ClientRequestFactory.SecPurposeHeader));

        return true;
    }
}
