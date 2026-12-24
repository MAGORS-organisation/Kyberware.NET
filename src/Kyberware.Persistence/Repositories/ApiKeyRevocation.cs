namespace Kyberware.Persistence.Repositories;

/// <summary>
/// What happened when an API key was asked to be revoked.
/// </summary>
public enum ApiKeyRevocation
{
    /// <summary>The key does not exist, belongs to another tenant, or is already revoked.</summary>
    NotFound = 0,

    /// <summary>The key is the last active one that can manage the tenant's keys. It stays active.</summary>
    LastKeyManager = 1,

    /// <summary>The key was revoked by this call.</summary>
    Revoked = 2,
}
