using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>A link the user named, found on the server by <see cref="LinkResolver"/>.</summary>
/// <param name="Link">The link as the server returned it; no further <c>GET</c> is needed.</param>
/// <param name="Kind">How the user named it.</param>
/// <param name="Reference">The reference as typed, trimmed.</param>
/// <param name="DomainGiven">Whether <c>--domain</c> was given.</param>
internal sealed record ResolvedLink(LinkResponse Link, LinkReferenceKind Kind, string Reference, bool DomainGiven);
