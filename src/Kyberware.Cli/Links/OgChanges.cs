namespace Kyberware.Cli.Links;

/// <summary>
/// The Open Graph options of one command line (<c>--og-title</c> and the rest), as
/// <see cref="LinkOptionParsers.ApplyOg"/> applies them. For every member: <see langword="null"/> =
/// the option was not given, <c>""</c> = remove that field, anything else = set it.
/// </summary>
/// <param name="Title"><c>--og-title</c>.</param>
/// <param name="Description"><c>--og-description</c>.</param>
/// <param name="ImageUrl"><c>--og-image</c>.</param>
/// <param name="SiteName"><c>--og-site-name</c>.</param>
/// <param name="Type"><c>--og-type</c>.</param>
/// <param name="TwitterCard"><c>--og-twitter-card</c>.</param>
internal sealed record OgChanges(
    string? Title,
    string? Description,
    string? ImageUrl,
    string? SiteName,
    string? Type,
    string? TwitterCard)
{
    /// <summary>Whether any of the options was given.</summary>
    public bool Any =>
        Title is not null || Description is not null || ImageUrl is not null
        || SiteName is not null || Type is not null || TwitterCard is not null;
}
