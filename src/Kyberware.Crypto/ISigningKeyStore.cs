namespace Kyberware.Crypto;

/// <summary>
/// Durable home of the signing keys. The seam between this module and the <c>signing_keys</c>
/// table.
/// </summary>
/// <remarks>
/// <para>
/// This project ships the configuration backed implementation and nothing else, on purpose:
/// <c>Kyberware.Crypto</c> must not know about EF Core or Npgsql. The control plane, which rotates its
/// webhook keys, registers a store over the <c>signing_keys</c> table instead.
/// </para>
/// <para>
/// Loading is asynchronous, which is why <see cref="KeyRing"/> never depends on it to produce its
/// first signer: a key ring that could not sign until a database answered would make the control
/// plane fail to start whenever the database is slow.
/// </para>
/// </remarks>
public interface ISigningKeyStore
{
    /// <summary>Loads every key stored for a purpose, retired ones included.</summary>
    /// <param name="purpose">Purpose, one of the constants on <see cref="SigningKeyPurposes"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The keys. Retired keys are part of the answer, because a signature made under one
    /// has to keep verifying until its window closes.</returns>
    ValueTask<IReadOnlyList<SigningKeyMaterial>> LoadAsync(string purpose, CancellationToken ct);

    /// <summary>
    /// Stores a key, makes it the current one of its purpose, and ends the key that was current. The store
    /// does all of it or nothing.
    /// </summary>
    /// <param name="material">The key, private half included. It replaces a stored key with the same
    /// identifier, so a key that signs again gets a new window.</param>
    /// <param name="replacedNotAfter">Instant after which the replaced key stops being accepted. A window
    /// that ends earlier stays as it is.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the change is durable.</returns>
    ValueTask SaveAsync(SigningKeyMaterial material, DateTimeOffset replacedNotAfter, CancellationToken ct);

    /// <summary>
    /// Stops a key from signing while keeping it acceptable for verification.
    /// </summary>
    /// <param name="kid">Identifier of the key to retire.</param>
    /// <param name="notAfter">Instant after which the key stops being accepted. Always in the
    /// future: a retirement that closed the window immediately would invalidate signatures made a
    /// moment earlier, which a key rotation must never do.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the change is durable.</returns>
    ValueTask RetireAsync(string kid, DateTimeOffset notAfter, CancellationToken ct);
}
