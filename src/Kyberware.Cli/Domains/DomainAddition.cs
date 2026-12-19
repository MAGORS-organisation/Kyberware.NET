using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>The outcome of <see cref="DomainOperations.AddAsync"/>.</summary>
/// <param name="Domain">The domain as the server created it.</param>
/// <param name="MadeDefault">Whether the new domain is the default domain for new links.</param>
/// <param name="Clearing">
/// What happened to the other domains marked default; <see cref="DefaultClearing.None"/> when the new
/// domain is not the default or the domain list could not be read.
/// </param>
internal sealed record DomainAddition(DomainResponse Domain, bool MadeDefault, DefaultClearing Clearing);
