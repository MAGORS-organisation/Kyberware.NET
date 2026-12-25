using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Workers;

/// <summary>
/// Refreshes the GeoIP database that the edge node reads (<c>Kyberware:Edge:GeoIp</c>).
/// </summary>
/// <remarks>
/// <para>
/// The hot path must never make an outgoing call to a third party, which is why the edge
/// resolves geography against a local database file and never against a service. A local file has
/// to be refreshed by something, and that something must not be the edge: a resolver that downloads
/// an archive while serving redirects is a latency incident waiting for a Tuesday. So the refresh
/// happens here, in the control plane, on the replica that holds the leader lock, and writes to a volume
/// that the edge nodes mount read-only. They notice the new file on their own.
/// </para>
/// <para>
/// Disabled by default, and that is a licensing decision rather than caution. GeoLite needs a
/// MaxMind account and a licence key, and the licence is the deployment's, not the engine's. A
/// deployment that ships the file by other means — a host directory, a configuration management
/// system, an air-gapped copy — leaves this off, which is why the edge treats a missing database as
/// "no geography" rather than as an error.
/// </para>
/// <para>
/// This class has the schedule only; <see cref="GeoIpDatabaseUpdater"/> does the work.
/// </para>
/// </remarks>
public sealed partial class GeoIpUpdateWorker : LeaderElectedBackgroundService
{
    /// <summary>Job name, used as the advisory lock key and the metric tag.</summary>
    public const string Job = "kyberware.worker.geoip-update";

    /// <summary>
    /// Longest time between two passes, in minutes. A pass looks at the age of the file first, so most
    /// passes do nothing, and a download that failed is tried again on the same day, not after a week.
    /// </summary>
    private const int MaxPassMinutes = 6 * 60;

    private readonly GeoIpDatabaseUpdater _updater;
    private readonly IOptionsMonitor<WorkerOptions> _options;
    private readonly ILogger<GeoIpUpdateWorker> _logger;

    /// <summary>
    /// Creates the worker.
    /// </summary>
    /// <param name="updater">Downloads and installs the database.</param>
    /// <param name="leader">Leader election.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="options">Worker options.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public GeoIpUpdateWorker(
        GeoIpDatabaseUpdater updater,
        PostgresLeaderLock leader,
        WorkerMetrics metrics,
        IOptionsMonitor<WorkerOptions> options,
        TimeProvider timeProvider,
        ILogger<GeoIpUpdateWorker> logger)
        : base(leader, metrics, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _updater = updater;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override string JobName => Job;

    /// <inheritdoc />
    protected override bool IsEnabled => _options.CurrentValue.Enabled && _options.CurrentValue.GeoIpUpdate.Enabled;

    /// <inheritdoc />
    protected override TimeSpan Interval => PassInterval(_options.CurrentValue.GeoIpUpdate);

    /// <inheritdoc />
    protected override bool RunAtStartup => _options.CurrentValue.GeoIpUpdate.RunAtStartup;

    /// <inheritdoc />
    protected override TimeSpan LockTimeout => TimeSpan.FromSeconds(_options.CurrentValue.LockTimeoutSeconds);

    /// <inheritdoc />
    protected override TimeSpan StartupJitter => TimeSpan.FromSeconds(_options.CurrentValue.StartupJitterSeconds);

    /// <inheritdoc />
    protected override async Task<string> RunPassAsync(CancellationToken cancellationToken)
    {
        GeoIpUpdateWorkerOptions options = _options.CurrentValue.GeoIpUpdate;
        GeoIpUpdateResult result = await _updater.UpdateAsync(options, cancellationToken);

        if (result.Installed)
        {
            Metrics.Items(Job, "geoip_bytes", result.Bytes);
            LogUpdated(_logger, options.DatabasePath!, result.Bytes);
        }

        return result.Summary;
    }

    /// <summary>Time between two passes: the age at which the database is due, but at most <see cref="MaxPassMinutes"/>.</summary>
    /// <param name="options">The options of this worker.</param>
    /// <returns>The time.</returns>
    internal static TimeSpan PassInterval(GeoIpUpdateWorkerOptions options) =>
        TimeSpan.FromMinutes(Math.Clamp(options.IntervalMinutes, 1, MaxPassMinutes));

    [LoggerMessage(
        EventId = 5660,
        Level = LogLevel.Information,
        Message = "The GeoIP database at {Path} was refreshed ({Bytes} bytes).")]
    private static partial void LogUpdated(ILogger logger, string path, long bytes);
}
