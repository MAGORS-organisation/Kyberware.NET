using System.Collections.Concurrent;

using Kyberware.Control.Features.Domains;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// The DNS of a control plane under test: the TXT records that a test published, and no others.
/// </summary>
/// <remarks>
/// A test network has no DNS in which to prove that a domain is owned. This is why the resolver is one of the
/// few services that a test replaces.
/// </remarks>
public sealed class PublishedTxtRecords : IDnsTxtResolver
{
    private readonly ConcurrentDictionary<string, string[]> _records = new(StringComparer.Ordinal);

    /// <summary>What happens while a control plane waits for the answer of DNS.</summary>
    public Func<Task>? DuringLookup { get; set; }

    /// <summary>Publishes the record that proves the ownership of a host.</summary>
    /// <param name="services">The services of the control plane that asks for the proof.</param>
    /// <param name="tenantId">The tenant that owns the host.</param>
    /// <param name="host">The host.</param>
    /// <returns>The value of the record.</returns>
    public string Publish(IServiceProvider services, Guid tenantId, string host)
    {
        string value = services.GetRequiredService<DomainOwnershipVerifier>().GetExpectedTxtValue(tenantId, host);
        _ = _records.AddOrUpdate(DomainOwnershipVerifier.GetTxtHost(host), [value], (_, others) => [.. others, value]);

        return value;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ResolveTxtAsync(string hostName, CancellationToken cancellationToken)
    {
        if (DuringLookup is { } change)
        {
            DuringLookup = null;
            await change();
        }

        return _records.TryGetValue(hostName, out string[]? values) ? values : [];
    }
}
