using Kyberware.Analytics.Postgres;
using Kyberware.Control.Infrastructure;
using Kyberware.Persistence;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Analytics;

/// <summary>How many reports and exports run at the same time, for each tenant and for this replica.</summary>
/// <remarks>
/// <para>
/// All tenants share the connections of a replica, and the rollup and the retention use the same ones as the reports. So a
/// tenant can have only a part of them, and the reports together leave <see cref="ConnectionsOfTheJobs"/> free.
/// </para>
/// <para>
/// Constants and not settings, as for the streams. The section "Rate Limits" of <c>README.md</c> has them.
/// </para>
/// </remarks>
public sealed class AnalyticsGate
{
    /// <summary>The most queries of reports of one tenant at the same time. The polls of its streams count too.</summary>
    public const int ReportsPerTenant = 4;

    /// <summary>The most queries of reports of one replica at the same time, if its pool has enough connections.</summary>
    public const int ReportsPerReplica = 12;

    /// <summary>The most polls of all streams of one tenant at the same time.</summary>
    public const int PollsPerTenant = 2;

    /// <summary>The most requests of one tenant that wait for a report to end.</summary>
    public const int WaitingReportsPerTenant = 16;

    /// <summary>The most analytics exports of one tenant at the same time.</summary>
    public const int ExportsPerTenant = 1;

    /// <summary>The most analytics exports of one replica at the same time.</summary>
    /// <remarks>
    /// An export with the most rows and with long keys keeps about 66 MiB until its client has the file. With more places, the
    /// exports could fill the memory that <c>deploy/docker-compose.yml</c> gives to the control plane (512 MiB).
    /// </remarks>
    public const int ExportsPerReplica = 2;

    /// <summary>The most archives of one tenant at the same time.</summary>
    public const int ArchivesPerTenant = 1;

    /// <summary>The most archives of one replica at the same time, if its pool has enough connections.</summary>
    public const int ArchivesPerReplica = 8;

    /// <summary>The connections that stay free for the rollup and the retention. Each of them uses one.</summary>
    internal const int ConnectionsOfTheJobs = NpgsqlAnalyticsConnectionFactory.SmallestPoolSize - 1;

    /// <summary>What <c>Retry-After</c> of a refused report has, in seconds.</summary>
    private const int RetryReportAfterSeconds = 5;

    /// <summary>What <c>Retry-After</c> of a refused export has, in seconds.</summary>
    private const int RetryExportAfterSeconds = 30;

    /// <summary>The longest wait of a request for a report.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>The longest wait of a request for an export, when other tenants use all places of the replica.</summary>
    internal static readonly TimeSpan ExportPatience = TimeSpan.FromSeconds(30);

    /// <summary>The archives use at most one part in this number of the connections of all other routes.</summary>
    private const int PartOfTheConnections = 4;

    private readonly TenantWorkLimiter _reports;
    private readonly TenantWorkLimiter _exports;
    private readonly TenantWorkLimiter _archives;

    /// <summary>Creates the gate.</summary>
    /// <param name="timeProvider">Clock that measures the waits.</param>
    /// <param name="persistence">The pool of all other routes. An archive holds one of its connections until its end.</param>
    /// <param name="connections">The pool of the reports. ClickHouse has none.</param>
    public AnalyticsGate(
        TimeProvider timeProvider,
        IOptions<KyberwarePersistenceOptions> persistence,
        IAnalyticsConnectionFactory? connections = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(persistence);

        ReportsAtOnce = connections is null
            ? ReportsPerReplica
            : Math.Clamp(connections.MaxConnections - ConnectionsOfTheJobs, 1, ReportsPerReplica);
        ArchivesAtOnce = Math.Clamp(persistence.Value.MaxPoolSize / PartOfTheConnections, 1, ArchivesPerReplica);
        _reports = new TenantWorkLimiter(
            ReportsPerTenant, ReportsAtOnce, PollsPerTenant, WaitingReportsPerTenant, waitsForOwnWork: true, timeProvider);
        _exports = new TenantWorkLimiter(ExportsPerTenant, ExportsPerReplica, 0, 1, waitsForOwnWork: false, timeProvider);
        _archives = new TenantWorkLimiter(ArchivesPerTenant, ArchivesAtOnce, 0, 1, waitsForOwnWork: false, timeProvider);
    }

    /// <summary>The most queries of reports of this replica at the same time.</summary>
    internal int ReportsAtOnce { get; }

    /// <summary>The most archives of this replica at the same time.</summary>
    internal int ArchivesAtOnce { get; }

    /// <summary>
    /// Takes a place for one report, and waits some seconds for it. The rows of a report are in memory until its client has the
    /// answer. So the caller gives the place back to the other tenants after the queries, and disposes it at the end of the answer.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place, or <see langword="null"/> when the answer is <see cref="TooManyReports"/>.</returns>
    internal Task<WorkPlace?> EnterReportAsync(Guid tenantId, CancellationToken cancellationToken) =>
        _reports.EnterAsync(tenantId, Patience, cancellationToken);

    /// <summary>Takes a place for one poll of a stream, and waits for it as long as necessary.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place.</returns>
    internal Task<WorkPlace> EnterPollAsync(Guid tenantId, CancellationToken cancellationToken) =>
        _reports.EnterInBackgroundAsync(tenantId, cancellationToken);

    /// <summary>
    /// Takes the place for an analytics export, from its query until the end of the answer. It waits some seconds for a place of
    /// the replica, and not for another export of the tenant.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place, or <see langword="null"/> when the answer is <see cref="TooManyExports"/>.</returns>
    internal Task<WorkPlace?> EnterExportAsync(Guid tenantId, CancellationToken cancellationToken) =>
        _exports.EnterAsync(tenantId, ExportPatience, cancellationToken);

    /// <summary>Takes the place for the archive of a tenant, until the end of the answer. It waits as an analytics export does.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place, or <see langword="null"/> when the answer is <see cref="TooManyExports"/>.</returns>
    internal Task<WorkPlace?> EnterArchiveAsync(Guid tenantId, CancellationToken cancellationToken) =>
        _archives.EnterAsync(tenantId, ExportPatience, cancellationToken);

    /// <summary>The answer to a request for a report that got no place.</summary>
    /// <returns>A problem document with the status 429.</returns>
    internal static IResult TooManyReports() => KyberwareProblem.RateLimited(
        RetryReportAfterSeconds,
        "Too many reports run at the same time. The Retry-After header says when to try again.");

    /// <summary>The answer to a request for an export that got no place.</summary>
    /// <returns>A problem document with the status 429.</returns>
    internal static IResult TooManyExports() => KyberwareProblem.RateLimited(
        RetryExportAfterSeconds,
        "Another export of the tenant is not complete, or other tenants use all places for exports. "
        + "The Retry-After header says when to try again.");
}
