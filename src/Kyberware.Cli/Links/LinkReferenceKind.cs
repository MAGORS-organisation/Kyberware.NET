namespace Kyberware.Cli.Links;

/// <summary>How the user named a link.</summary>
internal enum LinkReferenceKind
{
    /// <summary>By its id, a decimal number such as <c>7319422148110589953</c>.</summary>
    Id,

    /// <summary>By its slug, such as <c>autumn</c>.</summary>
    Slug,

    /// <summary>By its short URL, with or without the scheme, such as <c>go.example.com/autumn</c>.</summary>
    ShortUrl,
}
