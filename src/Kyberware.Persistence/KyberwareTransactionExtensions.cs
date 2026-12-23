using Microsoft.EntityFrameworkCore.Storage;

namespace Kyberware.Persistence;

/// <summary>
/// Runs several writes as one transaction under the retrying execution strategy.
/// </summary>
public static class KyberwareTransactionExtensions
{
    /// <summary>
    /// Runs work in one database transaction: the one already open on the context, or one of its own.
    /// </summary>
    /// <typeparam name="TResult">What the work returns.</typeparam>
    /// <param name="db">The control-plane context.</param>
    /// <param name="work">The reads and writes that belong together.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the work.</returns>
    /// <remarks>
    /// <para>
    /// The strategy repeats the whole work after a transient error. An attempt has to start from the
    /// database, not from what the failed one left in the change tracker, so the tracker is emptied
    /// before every attempt. The first attempt is no exception: work that relies on an entity loaded
    /// outside of it then fails always, and not only after an error.
    /// </para>
    /// <para>
    /// The tracker is emptied after a failure too. Otherwise the next save on the same context could
    /// store rows of the transaction that was rolled back.
    /// </para>
    /// <para>
    /// Work that joins an open transaction is committed, undone and repeated by whoever opened it.
    /// </para>
    /// </remarks>
    public static Task<TResult> InTransactionAsync<TResult>(
        this KyberwareDbContext db,
        Func<CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(work);

        if (db.Database.CurrentTransaction is not null)
        {
            return work(cancellationToken);
        }

        return db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                db.ChangeTracker.Clear();

                try
                {
                    await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
                    TResult result = await work(token);
                    await transaction.CommitAsync(token);

                    return result;
                }
                catch
                {
                    db.ChangeTracker.Clear();
                    throw;
                }
            },
            cancellationToken);
    }
}
