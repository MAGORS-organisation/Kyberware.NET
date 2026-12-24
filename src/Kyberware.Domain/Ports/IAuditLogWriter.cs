namespace Kyberware.Domain.Ports;

/// <summary>
/// Makes administrative changes together with the immutable audit log entries that record them.
/// </summary>
/// <remarks>
/// There is deliberately no way to write an entry on its own. An entry saved after its change can be
/// lost between the two writes, and the change is then in the database without anyone to answer for it.
/// </remarks>
public interface IAuditLogWriter
{
    /// <summary>
    /// Makes a change and records it in the audit log, in one database transaction.
    /// </summary>
    /// <typeparam name="TResult">What the change returns.</typeparam>
    /// <param name="change">
    /// Makes the change. It runs again from the start after a transient database error, so it loads the
    /// rows it changes itself, and it leaves to the caller everything a rollback does not undo, such as
    /// a cache invalidation.
    /// </param>
    /// <param name="describe">
    /// Describes the change from its result, or returns <see langword="null"/> when nothing was changed.
    /// The identifier, the tenant in scope and the time are filled in by the writer.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the change, once the change and its entry are committed.</returns>
    Task<TResult> RecordAsync<TResult>(
        Func<CancellationToken, Task<TResult>> change,
        Func<TResult, AuditLogEntry?> describe,
        CancellationToken cancellationToken);
}
