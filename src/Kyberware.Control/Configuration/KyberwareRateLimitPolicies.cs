namespace Kyberware.Control.Configuration;

/// <summary>
/// Names of the rate limiter policies. Every control-plane route carries exactly one.
/// </summary>
/// <remarks>
/// Constants rather than literals at the call site, because the middleware resolves a policy by
/// name at request time: a typo is not a compile error, it is a route that silently runs
/// unlimited. Naming them here makes the set enumerable and makes a missing registration fail at
/// startup instead of in production.
/// </remarks>
public static class KyberwareRateLimitPolicies
{
    /// <summary>
    /// Link creation: sixty a minute per API key, ten a minute while the tenant is new.
    /// </summary>
    public const string LinkCreate = "kyberware-link-create";

    /// <summary>Streamed bulk import: two concurrent batches per tenant.</summary>
    public const string Bulk = "kyberware-bulk";

    /// <summary>Ordinary reads.</summary>
    public const string Read = "kyberware-read";

    /// <summary>Administrative writes other than link creation.</summary>
    public const string Write = "kyberware-write";
}
