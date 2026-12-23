namespace Kyberware.Persistence.Repositories;

/// <summary>
/// What happened when a link was asked to be deleted.
/// </summary>
public enum LinkRemoval
{
    /// <summary>The link does not exist, belongs to another tenant, or is quarantined.</summary>
    NotFound = 0,

    /// <summary>The link has an abuse report that is not closed. The link and its reports stay.</summary>
    Reported = 1,

    /// <summary>The link was deleted by this call, with its revisions and its closed reports.</summary>
    Removed = 2,
}
