using System.Text.Json.Serialization;

using Kyberware.Persistence.Fast.Attribution;

namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// Source generated serialization metadata for the cached types that the shared kernel's own context
/// does not cover.
/// </summary>
/// <remarks>
/// <c>KyberwareDomainJsonContext</c> covers <see cref="LinkSnapshot"/>, which is the entry that matters for
/// latency. The two types here are cached by the edge as well — the association documents behind
/// <c>/.well-known/*</c> and the per-host runtime configuration — and every value that reaches the L2
/// cache has to be serializable without reflection, so they get a context in the
/// project that caches them rather than an addition to the binding contract.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(WellKnownDocument))]
[JsonSerializable(typeof(DomainRuntimeConfig))]
[JsonSerializable(typeof(CacheInvalidationMessage))]
[JsonSerializable(typeof(LoginHintCacheEntry))]
public sealed partial class FastPersistenceJsonContext : JsonSerializerContext;
