namespace Kyberware.Domain.Contracts;

/// <summary>
/// One historical revision of a link, as stored.
/// </summary>
/// <remarks>
/// <see cref="Snapshot"/> is the raw document written at the time. It is passed through rather than
/// re-serialized so that a revision round trips byte for byte;
/// <see cref="Kyberware.Domain.Contracts.LinkVersionResponse"/> exists for callers that want the snapshot
/// projected into the current response shape, which this endpoint deliberately does not do.
/// </remarks>
public sealed record LinkVersionSummary
{
    /// <summary>Revision number.</summary>
    public required int Version { get; init; }

    /// <summary>Operator who made the change.</summary>
    public Guid? ChangedBy { get; init; }

    /// <summary>When the change was made.</summary>
    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>Note supplied with the change.</summary>
    public string? ChangeNote { get; init; }

    /// <summary>The stored link document, exactly as it was written.</summary>
    public required JsonElement Snapshot { get; init; }
}
