using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Links;

/// <summary>
/// Finds the link a <c>&lt;link&gt;</c> argument names: its id, its slug, or its short URL with or
/// without the scheme. The server has no lookup by slug, so a slug is searched among the links
/// (<c>search=&lt;slug&gt;</c>, which also matches titles and treats <c>_</c> and <c>%</c> as
/// wildcards) and only an exact slug counts.
/// </summary>
internal sealed class LinkResolver
{
    /// <summary>The most pages read in search of a slug on any domain.</summary>
    public const int MaxPages = 25;

    /// <summary>The characters that end the first path segment of a short URL without a scheme.</summary>
    private static readonly char[] SegmentTerminators = ['/', '?', '#'];

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Finds the domains.</summary>
    private readonly DomainResolver _domains;

    /// <summary>Whether a read of one link waits out a rate limit (<c>retryOnRateLimit</c> of the client).</summary>
    private readonly bool _retryOnRateLimit;

    /// <summary>Creates the resolver.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="domains">
    /// Finds the domains, shared with the rest of the command so the list is read once. Its own rate limit
    /// behaviour is the one its caller gave it.
    /// </param>
    /// <param name="retryOnRateLimit">
    /// <see langword="true"/> to wait out a 429 on the read of a link by id, as every read of a part 7
    /// command does; the pages of a slug search wait it out always (<see cref="LinkPages"/>).
    /// <see langword="false"/>, the default, keeps the behaviour of the link commands.
    /// </param>
    public LinkResolver(KyberwareApiClient api, DomainResolver domains, bool retryOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(domains);
        _api = api;
        _domains = domains;
        _retryOnRateLimit = retryOnRateLimit;
    }

    /// <summary>Finds a link.</summary>
    /// <param name="reference">The link as typed: <c>autumn</c>, <c>go.example.com/autumn</c>, <c>https://go.example.com/autumn</c> or an id.</param>
    /// <param name="domain">The value of <c>--domain</c> (a host or a domain id), or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link and how it was named.</returns>
    /// <exception cref="CliException">
    /// The reference is empty or not a link reference, names another host than <c>--domain</c>, or
    /// matches links on several domains (exit code <see cref="ExitCodes.Usage"/>); the host or the link
    /// does not exist (exit code <see cref="ExitCodes.NotFound"/>); the key lacks <c>domains:read</c>.
    /// </exception>
    public async Task<ResolvedLink> ResolveAsync(string reference, string? domain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        string? domainText = string.IsNullOrWhiteSpace(domain) ? null : domain.Trim();
        bool domainGiven = domainText is not null;
        if (text.Length == 0)
        {
            throw new CliException("Name the link.", ExitCodes.Usage, "Use its slug, its short URL or its id.");
        }

        if (TrySplitShortUrl(text, out string urlHost, out string urlSlug))
        {
            return await ResolveShortUrlAsync(text, urlHost, urlSlug, domainText, cancellationToken);
        }

        bool digits = text.All(char.IsAsciiDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        if (digits)
        {
            try
            {
                LinkResponse byId = await _api.GetAsync<LinkResponse>(
                    LinkApi.Link(text),
                    null,
                    cancellationToken,
                    _retryOnRateLimit);
                return new ResolvedLink(byId, LinkReferenceKind.Id, text, domainGiven);
            }
            catch (KyberwareApiException ex) when (ex.IsNotFound)
            {
                // Not an id of this workspace; it may still be a slug made of digits.
            }
        }

        if (!SlugPolicy.TryNormalize(text, out string slug))
        {
            throw NotAReference(text);
        }

        Guid? domainId = domainText is null ? null : await _domains.ResolveIdAsync(domainText, cancellationToken);
        List<LinkResponse> matches = await FindBySlugAsync(slug, domainId, cancellationToken);
        if (matches.Count == 0)
        {
            string? host = domainId is Guid id
                ? (await _domains.TryGetAsync(id, cancellationToken))?.Host ?? domainText
                : null;
            string subject = digits ? "the id or slug " + text : "the slug " + slug;
            throw NotFound("There is no link with " + subject + (host is null ? "." : " on " + host + "."), slug);
        }

        if (matches.Count > 1)
        {
            string[] hosts = matches.Select(match => match.Host).Distinct(StringComparer.Ordinal).ToArray();
            throw new CliException(
                "The slug " + slug + " exists on several domains: " + string.Join(", ", hosts) + ".",
                ExitCodes.Usage,
                "Name the domain, for example `kyberware links get " + hosts[0] + "/" + slug + "`, or add --domain " + hosts[0] + ".");
        }

        return new ResolvedLink(matches[0], LinkReferenceKind.Slug, text, domainGiven);
    }

    /// <summary>
    /// Splits a short URL into its host and slug: an absolute <c>http</c> or <c>https</c> URL, or
    /// <c>host/slug</c> without a scheme when the text before the first <c>/</c> holds a dot.
    /// </summary>
    /// <param name="text">The reference, trimmed.</param>
    /// <param name="host">The host (with a port when one is given).</param>
    /// <param name="slug">The first path segment, unescaped; empty when there is none.</param>
    /// <returns><see langword="true"/> when the reference is a short URL.</returns>
    internal static bool TrySplitShortUrl(string text, out string host, out string slug)
    {
        ArgumentNullException.ThrowIfNull(text);

        host = string.Empty;
        slug = string.Empty;
        string rest;
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            host = uri.Authority;
            rest = uri.AbsolutePath.TrimStart('/');
        }
        else
        {
            int slash = text.IndexOf('/', StringComparison.Ordinal);
            if (slash <= 0 || !text[..slash].Contains('.', StringComparison.Ordinal))
            {
                return false;
            }

            host = text[..slash];
            rest = text[(slash + 1)..];
        }

        int end = rest.IndexOfAny(SegmentTerminators);
        string segment = end < 0 ? rest : rest[..end];
        slug = Uri.UnescapeDataString(segment);
        return true;
    }

    /// <summary>Finds the link of a short URL on its domain.</summary>
    /// <param name="text">The reference as typed.</param>
    /// <param name="urlHost">The host of the URL.</param>
    /// <param name="urlSlug">The slug of the URL.</param>
    /// <param name="domainText">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link.</returns>
    private async Task<ResolvedLink> ResolveShortUrlAsync(
        string text,
        string urlHost,
        string urlSlug,
        string? domainText,
        CancellationToken cancellationToken)
    {
        string hostOnly = StripPort(urlHost);
        if (domainText is not null && !Guid.TryParse(domainText, out _) && !SameHost(hostOnly, domainText))
        {
            throw DomainMismatch(hostOnly, domainText);
        }

        DomainResponse domain = await _domains.ResolveAsync(hostOnly, cancellationToken);
        if (domainText is not null && Guid.TryParse(domainText, out Guid domainId) && domain.Id != domainId)
        {
            throw DomainMismatch(hostOnly, domainText);
        }

        if (!SlugPolicy.TryNormalize(urlSlug, out string slug))
        {
            throw NotAReference(text);
        }

        List<LinkResponse> matches = await FindBySlugAsync(slug, domain.Id, cancellationToken);
        if (matches.Count == 0)
        {
            throw NotFound("There is no link with the slug " + slug + " on " + domain.Host + ".", slug);
        }

        return new ResolvedLink(matches[0], LinkReferenceKind.ShortUrl, text, domainText is not null);
    }

    /// <summary>
    /// Searches for a slug: exact matches among the search results, on one domain (reading every page
    /// until the first match, without a page cap) or on every domain (reading every page, at most
    /// <see cref="MaxPages"/>).
    /// </summary>
    /// <param name="slug">The normalized slug.</param>
    /// <param name="domainId">The domain, or <see langword="null"/> for every domain.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The links with exactly this slug.</returns>
    private async Task<List<LinkResponse>> FindBySlugAsync(string slug, Guid? domainId, CancellationToken cancellationToken)
    {
        LinkQuery query = new()
        {
            Search = slug,
            DomainId = domainId,
            IncludeQuarantined = true,
        };

        List<LinkResponse> matches = [];
        int pages = 0;
        await foreach (PagedResponse<LinkResponse> page in LinkPages.ReadAsync(_api, query, () => LinkApi.MaxPageSize, cancellationToken))
        {
            pages++;
            foreach (LinkResponse link in page.Items)
            {
                if (string.Equals(link.Slug, slug, StringComparison.Ordinal))
                {
                    matches.Add(link);
                    if (domainId is not null)
                    {
                        return matches;
                    }
                }
            }

            // The cap applies only to the search on every domain: with a known domain the short URL or
            // --domain is already the advice the cap would give, so the search reads on to the first match.
            if (domainId is null && pages >= MaxPages && !string.IsNullOrEmpty(page.NextCursor) && page.Items.Count > 0)
            {
                throw new CliException(
                    "Too many links match \"" + slug + "\" to find it among them.",
                    ExitCodes.Usage,
                    "Use the short URL or the id.");
            }
        }

        return matches;
    }

    /// <summary>Whether a host and the value of <c>--domain</c> name the same host.</summary>
    /// <param name="host">The host of the short URL.</param>
    /// <param name="domainText">The value of <c>--domain</c>.</param>
    /// <returns><see langword="true"/> for the same host after normalization.</returns>
    private static bool SameHost(string host, string domainText) =>
        HostNormalizer.TryNormalize(domainText, out string normalized)
            ? DomainResolver.SameHost(host, normalized)
            : string.Equals(host, domainText, StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes a port from a host, as the domain list holds hosts without one.</summary>
    /// <param name="host">The host, perhaps with a port.</param>
    /// <returns>The host alone.</returns>
    private static string StripPort(string host)
    {
        int colon = host.LastIndexOf(':');
        return colon > 0 && host[(colon + 1)..].All(char.IsAsciiDigit) ? host[..colon] : host;
    }

    /// <summary>The failure for a short URL whose host differs from <c>--domain</c>.</summary>
    /// <param name="urlHost">The host of the short URL.</param>
    /// <param name="domainText">The value of <c>--domain</c>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException DomainMismatch(string urlHost, string domainText) =>
        new("The short URL names " + urlHost + ", but --domain names " + domainText + ".", ExitCodes.Usage);

    /// <summary>The failure for text that is no link reference.</summary>
    /// <param name="text">The reference as typed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException NotAReference(string text) =>
        new("\"" + text + "\" is not a link id, slug or short URL.", ExitCodes.Usage);

    /// <summary>The failure for a slug no link has.</summary>
    /// <param name="message">The sentence.</param>
    /// <param name="slug">The slug, for the hint.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    private static CliException NotFound(string message, string slug) =>
        new(message, ExitCodes.NotFound, "`kyberware links list --search " + slug + "` lists links whose slug or title contains it.");
}
