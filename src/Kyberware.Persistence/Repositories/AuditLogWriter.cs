using System.Text.Json;

using Kyberware.Domain.Ports;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Appends entries to the administrative audit trail.
/// </summary>
/// <remarks>
/// Append only, by design and not merely by convention: there is no update and no delete on this
/// class. What keeps that compatible with the right to erasure is the shape of the entry — it
/// records an operator, an action, a configuration object and a time, and has nowhere to put an end
/// user identifier. An erasure request therefore only ever touches the click stream and the
/// attributions, where no retention obligation stands in the way.
/// </remarks>
public sealed class AuditLogWriter : IAuditLogWriter
{
    /// <summary>
    /// Metadata keys that would reintroduce end user data into the audit trail and are refused.
    /// </summary>
    private static readonly string[] ForbiddenMetadataKeys =
    [
        "click_id",
        "clickId",
        "install_id",
        "installId",
        "ip",
        "ip_hash",
        "ipHash",
        "ip_prefix",
        "ipPrefix",
        "user_agent",
        "userAgent",
        "login_key",
        "loginKey",
    ];

    private readonly KyberwareDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the writer.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="timeProvider">Clock used to stamp entries.</param>
    public AuditLogWriter(KyberwareDbContext db, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _db = db;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">
    /// The entry is incomplete, its metadata is not a JSON object, or the metadata carries a key that
    /// would identify an end user. The change is undone.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The context already holds changes that are not saved. An attempt starts with an empty change
    /// tracker, so they would be dropped while the entry says that they were made.
    /// </exception>
    public Task<TResult> RecordAsync<TResult>(
        Func<CancellationToken, Task<TResult>> change,
        Func<TResult, AuditLogEntry?> describe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(describe);

        if (_db.Database.CurrentTransaction is null && _db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "The context holds changes made before the recorded change. Make them inside it.");
        }

        return _db.InTransactionAsync(
            async token =>
            {
                TResult result = await change(token);

                if (describe(result) is AuditLogEntry entry)
                {
                    Validate(entry);
                    entry.OccurredAt = _timeProvider.GetUtcNow();

                    _db.AuditLog.Add(entry);
                    await _db.SaveChangesAsync(token);
                }

                return result;
            },
            cancellationToken);
    }

    /// <summary>Reads the audit trail of the tenant in scope, newest first.</summary>
    /// <param name="subjectType">Restrict to one kind of object, or <see langword="null"/>.</param>
    /// <param name="subjectId">Restrict to one object, or <see langword="null"/>.</param>
    /// <param name="limit">Maximum number of rows.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries.</returns>
    public async Task<IReadOnlyList<AuditLogEntry>> ReadAsync(
        string? subjectType,
        string? subjectId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        IQueryable<AuditLogEntry> query = _db.AuditLog.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(subjectType))
        {
            query = query.Where(e => e.SubjectType == subjectType);
        }

        if (!string.IsNullOrWhiteSpace(subjectId))
        {
            query = query.Where(e => e.SubjectId == subjectId);
        }

        return await query
            .OrderByDescending(e => e.OccurredAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Refuses an entry that is incomplete, and metadata that is not a JSON object or that carries an end
    /// user identifier.
    /// </summary>
    /// <param name="entry">The entry about to be written.</param>
    /// <exception cref="ArgumentException">The entry is unusable.</exception>
    /// <remarks>
    /// The invariant — that the audit trail never contains data about an end user — is
    /// worth nothing if it depends on every caller remembering it. This is the enforcement, checked
    /// on the way in, where the caller still knows what it was trying to write.
    /// </remarks>
    private static void Validate(AuditLogEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Action);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.SubjectType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.SubjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.ActorType);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(entry.Metadata);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException(
                "Audit metadata must be a JSON document.", nameof(entry), exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException(
                    "Audit metadata must be a JSON object.", nameof(entry));
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                foreach (string forbidden in ForbiddenMetadataKeys)
                {
                    if (string.Equals(property.Name, forbidden, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException(
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"Audit metadata must not carry '{property.Name}': the audit trail " +
                                $"is immutable and therefore may never contain data about an end " +
                                $"user."),
                            nameof(entry));
                    }
                }
            }
        }
    }
}
