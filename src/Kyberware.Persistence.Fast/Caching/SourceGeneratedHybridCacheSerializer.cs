using System.Buffers;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Extensions.Caching.Hybrid;

namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// A <c>HybridCache</c> serializer that writes one type through its source generated metadata.
/// </summary>
/// <typeparam name="T">The cached type.</typeparam>
/// <remarks>
/// The default <c>HybridCache</c> serializer resolves properties reflectively, which is the one thing
/// this assembly may not do. Holding the
/// <see cref="JsonTypeInfo{T}"/> instead makes serialization allocation-light, trim-safe and
/// ahead-of-time safe, and it fixes the wire format of an L2 entry to the same snake_case shape the
/// rest of the product uses.
/// </remarks>
internal sealed class SourceGeneratedHybridCacheSerializer<T> : IHybridCacheSerializer<T>
{
    private readonly JsonTypeInfo<T> _typeInfo;
    private readonly IHybridCacheReadObserver? _observer;

    /// <summary>Creates the serializer.</summary>
    /// <param name="typeInfo">Source generated metadata for <typeparamref name="T"/>.</param>
    /// <param name="observer">Optional observer notified on each L2 deserialization.</param>
    internal SourceGeneratedHybridCacheSerializer(
        JsonTypeInfo<T> typeInfo,
        IHybridCacheReadObserver? observer = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        _typeInfo = typeInfo;
        _observer = observer;
    }

    /// <inheritdoc />
    public T Deserialize(ReadOnlySequence<byte> source)
    {
        _observer?.RecordDistributedRead();
        var reader = new Utf8JsonReader(source);

        return JsonSerializer.Deserialize(ref reader, _typeInfo)!;
    }

    /// <inheritdoc />
    public void Serialize(T value, IBufferWriter<byte> target)
    {
        using var writer = new Utf8JsonWriter(target);

        JsonSerializer.Serialize(writer, value, _typeInfo);
    }
}
