using System.Text.Json;

namespace Kyberware.Persistence.Internal;

/// <summary>
/// Builds the history row that accompanies every change to a link, from whichever repository makes
/// the change, and reads the link from it again.
/// </summary>
/// <remarks>
/// A link's <c>version</c> is also its optimistic-concurrency token, so every write that changes
/// the row bumps it, and a history that skipped those bumps would have holes exactly where an
/// incident investigation looks. Editing, quarantining and releasing therefore all go through
/// here: one snapshot per version, taken after the change was applied to the instance.
/// </remarks>
internal static class LinkRevisions
{
    /// <summary>Creates the history row for the link's current version.</summary>
    /// <param name="link">The link, already carrying the new values and the new version.</param>
    /// <param name="changedBy">Who made the change, when a person did.</param>
    /// <param name="changeNote">Why it was made.</param>
    /// <param name="changedAt">When it was made.</param>
    /// <returns>The row to add to the context.</returns>
    internal static LinkVersion Create(Link link, Guid? changedBy, string? changeNote, DateTimeOffset changedAt)
    {
        ArgumentNullException.ThrowIfNull(link);

        return new LinkVersion
        {
            LinkId = link.Id,
            Version = link.Version,
            Snapshot = JsonSerializer.Serialize(link, KyberwarePersistenceJsonContext.Default.Link),
            ChangedBy = changedBy,
            ChangedAt = changedAt,
            ChangeNote = changeNote,
        };
    }

    /// <summary>Reads a link as one of its versions stored it.</summary>
    /// <param name="revision">The history row.</param>
    /// <param name="current">The link as it is now.</param>
    /// <returns>The link at this version, or <see langword="null"/> when the document cannot be read.</returns>
    /// <remarks>
    /// Another JSON object, for example the default of the column, gives a link too, with only default values. So the
    /// identifier and the version must be the ones of the row.
    /// </remarks>
    internal static Link? Read(LinkVersion revision, Link current)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(current);

        Link? state;

        try
        {
            state = JsonSerializer.Deserialize(revision.Snapshot, KyberwarePersistenceJsonContext.Default.Link);
        }
        catch (JsonException)
        {
            return null;
        }

        if (state is null || state.Id != revision.LinkId || state.Version != revision.Version)
        {
            return null;
        }

        // The save sets the times of a link after Create has made the document, so the document has the ones from before.
        // For the same reason, the row of the first version is a moment older than the link that it was made with.
        state.CreatedAt = current.CreatedAt;
        state.UpdatedAt =
            revision.Version == current.Version ? current.UpdatedAt
            : revision.ChangedAt < current.CreatedAt ? current.CreatedAt
            : revision.ChangedAt;

        return state;
    }
}
