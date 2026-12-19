using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>One page of <c>GET /api/v1/links</c>.</summary>
/// <param name="Items">The links on the page, newest first.</param>
/// <param name="NextCursor">
/// The cursor of the next page, or <see langword="null"/> at the end. The server sends one whenever a
/// page is full, so the last page can be empty.
/// </param>
internal sealed record LinkPage(IReadOnlyList<LinkResponse> Items, string? NextCursor);
