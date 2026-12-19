namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// Observes reads served out of the shared (L2) cache level.
/// </summary>
/// <remarks>
/// <c>HybridCache</c> only invokes a serializer when a value crosses the distributed level, so a
/// deserialization callback is the exact signal for an L2 hit.
/// </remarks>
public interface IHybridCacheReadObserver
{
    /// <summary>Records one value deserialized from the distributed (L2) cache.</summary>
    void RecordDistributedRead();
}
