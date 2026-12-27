using System.Collections.Concurrent;

using Kyberware.Crypto;

namespace Kyberware.ContractTests.Webhooks;

/// <summary>Keeps the signing keys in memory, instead of the table of the control plane.</summary>
internal sealed class InMemorySigningKeyStore : ISigningKeyStore
{
    private readonly ConcurrentDictionary<string, SigningKeyMaterial> _keys = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SigningKeyMaterial>> LoadAsync(string purpose, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<SigningKeyMaterial>>([.. _keys.Values.Where(key => key.Purpose == purpose)]);

    /// <inheritdoc />
    public ValueTask SaveAsync(SigningKeyMaterial material, DateTimeOffset replacedNotAfter, CancellationToken ct)
    {
        foreach (SigningKeyMaterial replaced in _keys.Values.Where(key => key.IsCurrent && key.Purpose == material.Purpose))
        {
            _keys[replaced.Kid] = replaced.Retire(replacedNotAfter);
        }

        _keys[material.Kid] = material;

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RetireAsync(string kid, DateTimeOffset notAfter, CancellationToken ct)
    {
        if (_keys.TryGetValue(kid, out SigningKeyMaterial? existing))
        {
            _keys[kid] = existing.Retire(notAfter);
        }

        return ValueTask.CompletedTask;
    }
}
