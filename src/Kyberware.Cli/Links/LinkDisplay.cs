using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// How links are named in output: the short link without its scheme (<c>go.example.com/autumn</c>),
/// and the reference that hints such as <c>kyberware links test &lt;ref&gt;</c> repeat.
/// </summary>
internal static class LinkDisplay
{
    /// <summary>The schemes a short URL starts with.</summary>
    private static readonly string[] Schemes = ["https://", "http://"];

    /// <summary>The short URL of a link without its scheme.</summary>
    /// <param name="link">The link.</param>
    /// <returns>For example <c>go.example.com/autumn</c>.</returns>
    public static string ShortLink(LinkResponse link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return ShortLink(link.ShortUrl);
    }

    /// <summary>A short URL without its scheme.</summary>
    /// <param name="shortUrl">The short URL, for example <c>https://go.example.com/autumn</c>.</param>
    /// <returns>For example <c>go.example.com/autumn</c>.</returns>
    public static string ShortLink(string shortUrl)
    {
        ArgumentNullException.ThrowIfNull(shortUrl);

        string text = shortUrl.Trim();
        foreach (string scheme in Schemes)
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return text[scheme.Length..];
            }
        }

        return text;
    }

    /// <summary>
    /// The reference hints repeat for a link the user named: the slug when the user typed a bare slug
    /// without <c>--domain</c> (it resolved uniquely, so it will again), the short link otherwise.
    /// </summary>
    /// <param name="resolved">The resolved link.</param>
    /// <returns>For example <c>autumn</c> or <c>go.example.com/autumn</c>.</returns>
    public static string HintReference(ResolvedLink resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return resolved.Kind == LinkReferenceKind.Slug && !resolved.DomainGiven
            ? resolved.Link.Slug
            : ShortLink(resolved.Link);
    }

    /// <summary>
    /// The reference hints repeat for a link just created: the slug, unless <c>--domain</c> was given or
    /// the workspace has more than one domain, where a slug alone could become ambiguous.
    /// </summary>
    /// <param name="created">The created link.</param>
    /// <param name="domainGiven">Whether <c>--domain</c> was given.</param>
    /// <param name="domainCount">How many domains the workspace has, as far as known.</param>
    /// <returns>For example <c>autumn</c> or <c>go.example.com/autumn</c>.</returns>
    public static string HintReference(LinkResponse created, bool domainGiven, int domainCount)
    {
        ArgumentNullException.ThrowIfNull(created);
        return !domainGiven && domainCount <= 1 ? created.Slug : ShortLink(created);
    }
}
