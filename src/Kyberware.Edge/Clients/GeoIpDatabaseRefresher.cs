using System.Diagnostics.CodeAnalysis;

using Kyberware.Edge.Configuration;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Edge.Clients;

/// <summary>
/// Background job that notices a replaced GeoIP database and asks
/// <see cref="MaxMindGeoIpResolver"/> to swap the reader.
/// </summary>
/// <remarks>
/// <para>
/// It watches, it does not download. No outbound third-party call is allowed from anything the
/// resolve path depends on, and the database is exactly that; the control plane downloads it
/// (<c>GeoIpUpdateWorker</c>), or the operator puts a new file there, and this loop's whole job is to
/// make the process pick the new file up without a restart.
/// </para>
/// <para>
/// A timer and not a file system watcher, because a watcher sees nothing when a different machine writes
/// to a shared volume. One look is one call to the file system, so the interval can be short: the data is
/// published twice a week, but the first database of a new installation should not wait for an hour. A
/// file that is half written does not open, and the next look tries it again.
/// </para>
/// </remarks>
public sealed partial class GeoIpDatabaseRefresher : BackgroundService
{
    private readonly MaxMindGeoIpResolver _resolver;
    private readonly GeoIpOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GeoIpDatabaseRefresher> _logger;

    /// <summary>Creates the refresher.</summary>
    /// <param name="resolver">The resolver whose reader is swapped.</param>
    /// <param name="options">Geographic options; supply the refresh interval.</param>
    /// <param name="timeProvider">Clock driving the timer.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public GeoIpDatabaseRefresher(
        MaxMindGeoIpResolver resolver,
        IOptions<GeoIpOptions> options,
        TimeProvider timeProvider,
        ILogger<GeoIpDatabaseRefresher> logger)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _resolver = resolver;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A background loop that dies takes the refresh with it for the life of the process. Every " +
                        "failure is logged and the loop continues with the database it already has, which is the " +
                        "explicit fallback.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.AutoUpdate)
        {
            AutoUpdateDisabled(_logger);
            return;
        }

        var period = TimeSpan.FromMinutes(_options.RefreshMinutes);

        using var timer = new PeriodicTimer(period, _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    return;
                }

                _ = _resolver.Reload();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                RefreshFailed(_logger, exception);
            }
        }
    }

    [LoggerMessage(
        EventId = 1016,
        Level = LogLevel.Information,
        Message = "Automatic reload of the geographic database is disabled; the file loaded at start-up is used for the life of the process.")]
    private static partial void AutoUpdateDisabled(ILogger logger);

    [LoggerMessage(
        EventId = 1017,
        Level = LogLevel.Warning,
        Message = "The geographic database refresh tick failed; the previously loaded database keeps serving.")]
    private static partial void RefreshFailed(ILogger logger, Exception exception);
}
