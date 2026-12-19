namespace Kyberware.Domain.Crypto;

/// <summary>
/// Remembers the identifiers of single use tokens so that one cannot be presented twice
/// (replay protection over <c>jti</c>, with a time to live).
/// </summary>
/// <remarks>
/// The process-local implementation (<c>Kyberware.Crypto.InMemoryTokenReplayGuard</c>) is correct for
/// a single instance; horizontally scaled deployments use a shared implementation
/// (<c>Kyberware.Persistence.Fast.Caching.ValkeyTokenReplayGuard</c>) so that a token consumed on one
/// node is refused on every other.
/// </remarks>
public interface ITokenReplayGuard
{
    /// <summary>
    /// Records an identifier as consumed, if it was not already.
    /// </summary>
    /// <param name="jti">The token identifier.</param>
    /// <param name="expiresAt">Expiry of the token. The guard only has to remember the identifier
    /// until then: after expiry the token is refused on its own <c>exp</c>, so keeping it longer
    /// buys nothing and costs memory.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when the identifier had not been seen and is now consumed;
    /// <see langword="false"/> when it was already used, or when the guard cannot take
    /// responsibility for it. The false case is a refusal, never a silent pass.</returns>
    ValueTask<bool> TryConsumeAsync(string jti, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>
    /// Records an identifier as consumed and distinguishes a replay or expiry from a backing-store outage.
    /// </summary>
    /// <param name="jti">The token identifier.</param>
    /// <param name="expiresAt">Expiry of the token.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The consume outcome.</returns>
    async ValueTask<TokenConsumeOutcome> ConsumeAsync(string jti, DateTimeOffset expiresAt, CancellationToken ct) =>
        await TryConsumeAsync(jti, expiresAt, ct).ConfigureAwait(false)
            ? TokenConsumeOutcome.Consumed
            : TokenConsumeOutcome.Rejected;
}
