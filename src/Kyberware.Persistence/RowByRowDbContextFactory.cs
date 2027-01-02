using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kyberware.Persistence;

/// <summary>Makes contexts that give the rows of a query while they arrive, for a query without a limit.</summary>
/// <remarks>
/// With <see cref="KyberwarePersistenceOptions.MaxRetryCount"/> above zero, EF Core reads the complete result of each query into
/// memory before it gives the first row, because it cannot repeat a query whose rows are in use. The contexts of this
/// factory do not repeat a query. They use the same connections as the other ones.
/// </remarks>
/// <param name="options">The options of the usual context.</param>
/// <param name="tenantContext">Source of the tenant that each query is scoped to.</param>
/// <param name="timeProvider">Clock.</param>
public sealed class RowByRowDbContextFactory(
    DbContextOptions<KyberwareDbContext> options,
    ITenantContext tenantContext,
    TimeProvider timeProvider)
{
    /// <summary>Makes a context. The caller disposes it.</summary>
    /// <returns>The context.</returns>
    public KyberwareDbContext Create() =>
        new(
            new DbContextOptionsBuilder<KyberwareDbContext>(options)
                .UseNpgsql(static npgsql => npgsql.ExecutionStrategy(static dependencies => new NonRetryingExecutionStrategy(dependencies)))
                .Options,
            tenantContext,
            timeProvider);
}
