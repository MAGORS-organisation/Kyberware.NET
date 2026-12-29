using System.Collections.Concurrent;

namespace Kyberware.Edge.Telemetry;

/// <summary>
/// Domains whose Apple or Android association file this node could not make at its last try, behind the
/// <c>kyberware_edge_domain_verification_failures</c> gauge.
/// </summary>
/// <remarks>
/// <para>
/// A broken association file is invisible from the outside: universal links silently stop opening
/// the application and every click quietly degrades to the web fallback, which looks like a drop in
/// conversion rather than an incident. An alert therefore belongs on this gauge, and the gauge
/// needs something to count.
/// </para>
/// <para>
/// The registry is a set rather than a counter so that a domain failing on every request is counted
/// once, and so that a domain that starts working again removes itself. It is written by whatever
/// serves <c>/.well-known/*</c> and read only by the metric. Only a registered domain belongs here: each
/// visitor can invent a host, and nobody would ask for it again and so remove it.
/// </para>
/// </remarks>
public sealed class DomainVerificationFailureRegistry
{
    private readonly ConcurrentDictionary<(string Host, string Document), byte> _failing = new();

    /// <summary>Number of domains with at least one file in a failed state.</summary>
    public int Count => _failing.Keys.Select(file => file.Host).Distinct(StringComparer.Ordinal).Count();

    /// <summary>
    /// Records the current state of one association file.
    /// </summary>
    /// <param name="host">Normalized host of a registered domain.</param>
    /// <param name="document">Name of the file. The two files of a domain fail and work independently.</param>
    /// <param name="failed"><see langword="true"/> when the node could not make the file.</param>
    /// <exception cref="ArgumentException"><paramref name="host"/> or <paramref name="document"/> is null or blank.</exception>
    public void Report(string host, string document, bool failed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(document);

        if (failed)
        {
            _failing[(host, document)] = 0;
        }
        else
        {
            _ = _failing.TryRemove((host, document), out _);
        }
    }
}
