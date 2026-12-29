namespace Kyberware.Persistence.Repositories;

/// <summary>
/// A domain has <see cref="AppRepository.MaxAppsPerDomain"/> applications, so it gets no further one. The exception undoes the
/// full change of the request.
/// </summary>
/// <param name="host">The host of the domain.</param>
public sealed class DomainFullException(string host)
    : Exception(string.Create(CultureInfo.InvariantCulture, $"The domain {host} already has {AppRepository.MaxAppsPerDomain} applications."));
