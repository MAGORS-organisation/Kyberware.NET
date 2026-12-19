namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// The document <c>kyberware links delete</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "short_url", "deleted"}</c>, also when the user kept the link.
/// </summary>
/// <param name="Id">The id of the link, a decimal string.</param>
/// <param name="ShortUrl">The short URL of the link, with its scheme.</param>
/// <param name="Deleted">
/// <see langword="true"/> when the link was deleted; <see langword="false"/> when the user kept it.
/// </param>
internal sealed record LinkDeleteResult(string Id, string ShortUrl, bool Deleted);
