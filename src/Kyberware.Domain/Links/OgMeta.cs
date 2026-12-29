namespace Kyberware.Domain.Links;

/// <summary>Open Graph and Twitter Card metadata for the preview of a short link and for the interstitial.</summary>
/// <remarks>
/// Social crawlers do not follow redirects reliably and do not run JavaScript, so a link shared on a
/// social network is only ever as good as the static HTML the edge returns to the crawler.
/// These values are that HTML's entire content.
/// </remarks>
public sealed record OgMeta
{
    /// <summary>The most characters of each text. The image URL has the same limit, as each other URL.</summary>
    public const int MaxTextLength = 2048;

    /// <summary>Default value for <see cref="Type"/>.</summary>
    public const string DefaultType = "website";

    /// <summary>Default value for <see cref="TwitterCard"/>.</summary>
    public const string DefaultTwitterCard = "summary_large_image";

    /// <summary><c>og:title</c>. It can have at most 2,048 characters.</summary>
    public string? Title { get; init; }

    /// <summary><c>og:description</c>. It can have at most 2,048 characters.</summary>
    public string? Description { get; init; }

    /// <summary><c>og:image</c>. It must be an absolute URL with at most 2,048 characters.</summary>
    public string? ImageUrl { get; init; }

    /// <summary><c>og:site_name</c>. It can have at most 2,048 characters.</summary>
    public string? SiteName { get; init; }

    /// <summary><c>og:type</c>. Without it, the page has <c>website</c>. It can have at most 2,048 characters.</summary>
    public string? Type { get; init; }

    /// <summary><c>twitter:card</c>. Without it, the page has <c>summary_large_image</c>. It can have at most 2,048 characters.</summary>
    public string? TwitterCard { get; init; }

    /// <summary>Metadata with nothing set beyond the two format defaults.</summary>
    public static OgMeta Empty { get; } = new()
    {
        Type = DefaultType,
        TwitterCard = DefaultTwitterCard,
    };

    /// <summary>
    /// Layers this metadata over a fallback, field by field: a value set here wins, an unset one is taken
    /// from <paramref name="fallback"/>, and anything still missing afterwards falls back to the format
    /// defaults. This is how a link inherits its domain's default Open Graph configuration.
    /// </summary>
    /// <param name="fallback">The lower-priority metadata, typically the link domain's default. May be <see langword="null"/>.</param>
    /// <returns>A new instance; neither operand is modified.</returns>
    public OgMeta MergeWith(OgMeta? fallback) => new()
    {
        Title = Coalesce(Title, fallback?.Title),
        Description = Coalesce(Description, fallback?.Description),
        ImageUrl = Coalesce(ImageUrl, fallback?.ImageUrl),
        SiteName = Coalesce(SiteName, fallback?.SiteName),
        Type = Coalesce(Type, fallback?.Type) ?? DefaultType,
        TwitterCard = Coalesce(TwitterCard, fallback?.TwitterCard) ?? DefaultTwitterCard,
    };

    private static string? Coalesce(string? primary, string? fallback) =>
        string.IsNullOrWhiteSpace(primary) ? (string.IsNullOrWhiteSpace(fallback) ? null : fallback) : primary;
}
