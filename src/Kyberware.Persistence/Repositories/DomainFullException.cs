namespace Kyberware.Persistence.Repositories;

/// <summary>
/// A domain has <see cref="AppRepository.MaxAppsPerDomain"/> applications or more, so it gets no further one. The exception undoes
/// the full change of the request.
/// </summary>
/// <param name="host">The host of the domain.</param>
/// <param name="count">The number of its applications.</param>
public sealed class DomainFullException(string host, int count) : Exception(string.Create(
    CultureInfo.InvariantCulture,
    $"The domain {host} already has {count} applications, and a domain can have at most {AppRepository.MaxAppsPerDomain}."));
