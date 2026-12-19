using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>A link before and after a write of <see cref="LinkUpdater"/>.</summary>
/// <param name="Before">
/// The link the request was built from: the resolved link, or the link read again after a write
/// conflict.
/// </param>
/// <param name="After">The link as the server returned it after the write.</param>
internal sealed record LinkUpdate(LinkResponse Before, LinkResponse After);
