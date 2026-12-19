namespace Kyberware.Domain.Crypto;

/// <summary>
/// Outcome of attempting to consume a single-use token identifier in an <see cref="ITokenReplayGuard"/>.
/// </summary>
public enum TokenConsumeOutcome
{
    /// <summary>The identifier was not previously seen and is now recorded as consumed.</summary>
    Consumed = 0,

    /// <summary>The identifier was already consumed or has already expired.</summary>
    Rejected = 1,

    /// <summary>The replay guard could not persist the marker because its backing store was unavailable.</summary>
    Unavailable = 2,
}
