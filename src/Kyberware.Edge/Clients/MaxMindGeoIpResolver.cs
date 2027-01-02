using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

using Kyberware.Domain.Clients;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Telemetry;

using MaxMind.Db;
using MaxMind.GeoIP2;
using MaxMind.GeoIP2.Responses;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Edge.Clients;

/// <summary>
/// Offline geographic lookup over a MaxMind GeoLite2 or GeoIP2 database that is held in memory.
/// </summary>
/// <remarks>
/// <para>
/// One constraint shapes this class: the resolve path makes no outbound third-party
/// call, geographic lookup included. The database is therefore a local file, read once at start-up,
/// and a lookup is a tree walk with no allocation beyond the response object.
/// </para>
/// <para>
/// The file is copied into memory (<see cref="FileAccessMode.Memory"/>) and not mapped. A mapping stays
/// tied to the file. While somebody overwrites the file in place, as <c>cp</c> does, or when a file
/// server drops the replaced file, a lookup touches a page that is gone and the runtime ends the
/// process; no exception handler can stop that. After the copy, the reader still has the layout of the
/// old file and finds wrong countries. A private copy costs the size of the file, and twice that for one
/// refresh interval after a reload. A file for which the process has no memory is refused before it is read,
/// because the system ends a container that needs more than its limit, and the next start would read it again.
/// </para>
/// <para>
/// A missing, unreadable or corrupt database is not an error condition. Country stays
/// <see langword="null"/>, every geo-dependent routing rule therefore fails to match and evaluation
/// falls through to the default rule, and <c>kyberware_geoip_available</c> drops to zero so that the
/// operator is told. Nothing on the resolve path ever sees an exception from here — a redirect that
/// fails because a data file was replaced badly would be a self-inflicted outage.
/// </para>
/// <para>
/// Refreshing the file itself is not done here, because downloading it would be an outbound call, which
/// is ruled out: the control plane does it (<c>GeoIpUpdateWorker</c>), or the operator. What this class
/// does is notice that the file on disk was replaced and swap the reader, which
/// <see cref="GeoIpDatabaseRefresher"/> asks it to do on a timer.
/// </para>
/// </remarks>
public sealed partial class MaxMindGeoIpResolver : IGeoIpResolver, IDisposable
{
    /// <summary>Value of <c>Kyberware:Edge:GeoIp:Provider</c> that selects this resolver.</summary>
    /// <remarks>The name is older than the change from a mapping to a copy. It is configuration, so it stays.</remarks>
    public const string ProviderName = "MaxMindMmap";

    /// <summary>
    /// How long a replaced database stays open at least. A lookup takes microseconds; the rest is for a
    /// thread that has no processor for a while.
    /// </summary>
    private static readonly TimeSpan LongestLookup = TimeSpan.FromSeconds(30);

    /// <summary>
    /// What the rest of the process needs of the memory that the runtime knows. In a container, the runtime knows 75% of the
    /// limit. The other 25% are for the cache of short links, which takes at most as much.
    /// </summary>
    internal const long ReservedBytes = 128L << 20;

    private readonly GeoIpOptions _options;
    private readonly EdgeMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MaxMindGeoIpResolver> _logger;
    private readonly Func<long> _memoryLimit;
    private readonly Lock _reloadGate = new();

    private volatile Database? _current;
    private Database? _retired;
    private long _retiredAt;
    private (FileVersion Version, Exception Reason)? _refused;
    private string? _reportedProblem;
    private long _lostBytes;
    private bool _disposed;

    /// <summary>
    /// Opens the database, or records that it is unavailable and carries on.
    /// </summary>
    /// <param name="options">Geographic options; supply the provider and the file path.</param>
    /// <param name="metrics">Edge instruments; <c>kyberware_geoip_available</c> is published from here.</param>
    /// <param name="timeProvider">Clock, which says when a replaced database can be closed.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public MaxMindGeoIpResolver(
        IOptions<GeoIpOptions> options,
        EdgeMetrics metrics,
        TimeProvider timeProvider,
        ILogger<MaxMindGeoIpResolver> logger)
        : this(options, metrics, timeProvider, logger, static () => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
    {
    }

    /// <summary>Opens the database in a process whose memory limit the caller controls.</summary>
    /// <param name="options">Geographic options; supply the provider and the file path.</param>
    /// <param name="metrics">Edge instruments.</param>
    /// <param name="timeProvider">Clock, which says when a replaced database can be closed.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="memoryLimit">The memory that the runtime knows, in bytes.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal MaxMindGeoIpResolver(
        IOptions<GeoIpOptions> options,
        EdgeMetrics metrics,
        TimeProvider timeProvider,
        ILogger<MaxMindGeoIpResolver> logger,
        Func<long> memoryLimit)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _logger = logger;
        _memoryLimit = memoryLimit;

        // Loading in the constructor rather than lazily is deliberate: the resolver is a singleton
        // resolved during start-up, so the first request never pays for opening the file, and an
        // operator who mistyped the path is told in the start-up log rather than by a silent absence
        // of country data days later.
        _ = Reload();
    }

    /// <inheritdoc />
    public bool IsAvailable => _current is not null;

    /// <summary>Path the resolver was configured with, for diagnostics.</summary>
    public string ConfiguredPath => _options.Path ?? string.Empty;

    /// <summary>Whether the memory of a replaced database is still in use, for diagnostics.</summary>
    internal bool HoldsReplacedDatabase => _retired is not null;

    /// <inheritdoc />
    /// <remarks>
    /// Returns <see langword="null"/> rather than throwing for every failure mode there is: no
    /// database, an address the database does not cover, a private or loopback address, or a reader
    /// that was disposed by a reload a moment ago. The caller treats all of them the same way.
    /// </remarks>
    public GeoLocation? Resolve(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
        {
            return null;
        }

        // A reverse proxy on the same host reaches the edge over ::ffff:10.0.0.7 rather than 10.0.0.7,
        // so the mapped form is unwrapped before anything looks at the ranges below.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // No loopback, link-local or RFC 1918 address is in any geographic database, and all of them
        // are common in front of a proxy that was not configured to forward the client address.
        // Skipping them turns a guaranteed miss into a branch.
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || IsPrivateV4(address))
        {
            return null;
        }

        Database? database = _current;

        if (database is null)
        {
            return null;
        }

        return Lookup(database, address);
    }

    /// <summary>
    /// Re-reads the database file if it changed on disk, and swaps the reader when it did.
    /// </summary>
    /// <returns><see langword="true"/> when a new reader was installed.</returns>
    /// <remarks>
    /// <para>
    /// Change detection is length plus last-write time. Hashing the file would be exact and would also
    /// read a hundred megabytes off disk on every tick to answer a question that the file system has
    /// already answered; a replacement that preserves both values is not a scenario the MaxMind
    /// distribution produces.
    /// </para>
    /// <para>
    /// The reader being replaced is not disposed here. A request that started before the swap may
    /// still be reading the old data, and the reader works on the memory directly: when this memory goes
    /// away during a lookup, the runtime ends the process. The reader is held in <c>_retired</c> instead,
    /// and the next call disposes it, whether the file changed again or not. After a load that took longer
    /// than the interval of the timer, the next call comes at once. It then does nothing and leaves the
    /// work to the one after it.
    /// </para>
    /// <para>
    /// A file that the reader refused is not opened again until it changes. The library copies the file
    /// into memory before it looks at the content, and it never releases the copy of a file that it
    /// refuses (<c>MaxMind.Db</c> 5.3.0). One try for each look would use up the memory limit of a
    /// container within an hour.
    /// </para>
    /// </remarks>
    public bool Reload()
    {
        if (!string.Equals(_options.Provider, ProviderName, StringComparison.Ordinal))
        {
            EdgeLog.GeoIpDisabled(_logger);
            _metrics.SetGeoIpAvailable(false);
            return false;
        }

        string? path = string.IsNullOrWhiteSpace(_options.Path) ? null : _options.Path.Trim();

        if (path is null)
        {
            EdgeLog.GeoIpUnavailable(_logger, "(unset)");
            _metrics.SetGeoIpAvailable(_current is not null);
            return false;
        }

        lock (_reloadGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return ReloadCore(path);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_reloadGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // The field first, so that no lookup starts on a reader that is about to go away.
            Database? current = _current;
            _current = null;

            current?.Dispose();
            _retired?.Dispose();
            _retired = null;
        }
    }

    /// <summary>
    /// Opens the file and installs the reader. Runs under <c>_reloadGate</c>.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A missing or corrupt geographic database must degrade to country=null and an " +
                        "alert-worthy metric. Every failure is logged and the branch ends in an explicit denial of " +
                        "geographic data.")]
    private bool ReloadCore(string path)
    {
        if (_retired is not null)
        {
            if (_timeProvider.GetElapsedTime(_retiredAt) < LongestLookup)
            {
                return false;
            }

            _retired.Dispose();
            _retired = null;
        }

        FileVersion version;

        try
        {
            FileInfo file = new(path);

            // On Linux, a link has a size and a time of its own, and they say nothing about its file.
            file = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;

            if (!file.Exists)
            {
                if (IsNewProblem("missing"))
                {
                    EdgeLog.GeoIpUnavailable(_logger, path);
                }

                _metrics.SetGeoIpAvailable(_current is not null);
                return false;
            }

            version = new FileVersion(file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception exception)
        {
            return KeepLoaded(path, version: default, exception);
        }

        Database? existing = _current;

        if (existing is not null && existing.Version == version)
        {
            _reportedProblem = null;
            _metrics.SetGeoIpAvailable(true);
            return false;
        }

        if (_refused is { } refused && refused.Version == version)
        {
            return KeepLoaded(path, version, refused.Reason);
        }

        long room = _memoryLimit() - ReservedBytes - (existing?.Version.Length ?? 0) - _lostBytes;

        if (version.Length > room)
        {
            var tooLarge = new InvalidDataException(string.Create(
                CultureInfo.InvariantCulture,
                $"The file has {version.Length >> 20} MiB, and the edge node has memory for {Math.Max(0, room) >> 20} MiB. Increase KYBERWARE_EDGE_MEMORY, or edge.resources.limits.memory with Helm, by two times the size of the file."));
            _refused = (version, tooLarge);

            return KeepLoaded(path, version, tooLarge);
        }

        DatabaseReader? reader = null;

        try
        {
            if (!HasMetadata(path))
            {
                // Half of a copy, an archive or an HTML page. This look costs almost nothing, so the next call
                // takes it again: the end of a copy does not always change the size and the time of the file.
                return KeepLoaded(path, version, new InvalidDataException(
                    "The file does not end with the metadata of a MaxMind database. It is incomplete, it is still packed, or it is another file."));
            }

            reader = new DatabaseReader(path, FileAccessMode.Memory);

            string databaseType = reader.Metadata.DatabaseType;
            var built = new DateTimeOffset(reader.Metadata.BuildDate, TimeSpan.Zero);

            if (!GeoIpDatabaseFormat.HasCountries(databaseType))
            {
                // Every lookup in it would throw, and the metric would still say that geography works.
                throw new InvalidDataException(
                    $"A {databaseType} database has no country that the edge node can read. Use a City or a Country edition.");
            }

            var opened = new Database(reader, databaseType, version);

            reader = null;

            _retired = existing;
            _current = opened;
            _retiredAt = _timeProvider.GetTimestamp();
            _refused = null;
            _reportedProblem = null;

            _metrics.SetGeoIpAvailable(true);
            _metrics.SetGeoIpBuilt(built);

            if (existing is null)
            {
                EdgeLog.GeoIpLoaded(_logger, path, databaseType, built);
            }
            else
            {
                EdgeLog.GeoIpReloaded(_logger, path, databaseType, built);
            }

            return true;
        }
        catch (Exception exception)
        {
            reader?.Dispose();

            // An error of the file system or a lack of memory says nothing about the content and can go away.
            if (exception is not (IOException or UnauthorizedAccessException or OutOfMemoryException))
            {
                _refused = (version, exception);

                // Without a reader, the library refused the content, and its copy stays in memory.
                _lostBytes += reader is null ? version.Length : 0;
            }

            return KeepLoaded(path, version, exception);
        }
    }

    /// <summary>
    /// Whether the file has the metadata that every database has at its end. A normal read, because the
    /// reader library can only answer this at the cost of a copy that it does not release.
    /// </summary>
    private static bool HasMetadata(string path)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        byte[] end = new byte[(int)Math.Min(file.Length, GeoIpDatabaseFormat.MaxMetadataBytes)];
        file.Seek(-end.Length, SeekOrigin.End);
        file.ReadExactly(end);

        return GeoIpDatabaseFormat.TryReadEdition(end, out _);
    }

    /// <summary>Reports a file that cannot be used, once, and stays with the data that is loaded.</summary>
    /// <returns><see langword="false"/>, because no reader was installed.</returns>
    /// <remarks>
    /// A replacement that turned out to be truncated must not take working geographic data away with it.
    /// </remarks>
    private bool KeepLoaded(string path, FileVersion version, Exception reason)
    {
        if (IsNewProblem(string.Create(
            CultureInfo.InvariantCulture,
            $"{reason.GetType().Name} {version.Length} {version.LastWriteUtc.Ticks}")))
        {
            EdgeLog.GeoIpLoadFailed(_logger, path, reason);
        }

        _metrics.SetGeoIpAvailable(_current is not null);
        return false;
    }

    /// <summary>
    /// Whether a problem differs from the one that was logged last. A file that stays missing or broken
    /// is looked at every few minutes, and one line about it is enough until the file is good again.
    /// </summary>
    private bool IsNewProblem(string problem)
    {
        if (string.Equals(_reportedProblem, problem, StringComparison.Ordinal))
        {
            return false;
        }

        _reportedProblem = problem;
        return true;
    }

    /// <summary>Performs one lookup, turning every failure into "unknown".</summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A geographic lookup must never fail a redirect. The branch ends in a null location, " +
                        "which is the explicit deny-by-default outcome.")]
    private GeoLocation? Lookup(Database database, IPAddress address)
    {
        try
        {
            if (database.IsCityDatabase)
            {
                if (!database.Reader.TryCity(address, out CityResponse? city) || city is null)
                {
                    return null;
                }

                return new GeoLocation
                {
                    Country = city.Country.IsoCode,
                    Region = city.MostSpecificSubdivision.IsoCode,
                    City = city.City.Name,
                };
            }

            if (!database.Reader.TryCountry(address, out CountryResponse? country) || country is null)
            {
                return null;
            }

            return new GeoLocation { Country = country.Country.IsoCode };
        }
        catch (Exception exception)
        {
            LookupFailed(_logger, exception);
            return null;
        }
    }

    /// <summary>
    /// Whether an IPv4 address is in one of the RFC 1918 ranges or the RFC 6598 shared range.
    /// </summary>
    private static bool IsPrivateV4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];

        if (!address.TryWriteBytes(bytes, out int written) || written != 4)
        {
            return false;
        }

        return bytes[0] switch
        {
            10 => true,
            127 => true,
            169 when bytes[1] == 254 => true,
            172 when bytes[1] >= 16 && bytes[1] <= 31 => true,
            192 when bytes[1] == 168 => true,
            100 when bytes[1] >= 64 && bytes[1] <= 127 => true,
            _ => false,
        };
    }

    [LoggerMessage(
        EventId = 1015,
        Level = LogLevel.Debug,
        Message = "Geographic lookup failed; the request is treated as having no geographic data.")]
    private static partial void LookupFailed(ILogger logger, Exception exception);

    /// <summary>What tells one content of the file from another without reading it.</summary>
    private readonly record struct FileVersion(long Length, DateTime LastWriteUtc);

    /// <summary>
    /// One opened database file: the reader plus the version of the file it was opened from.
    /// </summary>
    private sealed class Database : IDisposable
    {
        internal Database(DatabaseReader reader, string databaseType, FileVersion version)
        {
            Reader = reader;
            Version = version;

            // GeoLite2-City and GeoIP2-City expose subdivisions and city names; the Country editions do
            // not, and asking one of them for a city throws rather than returning nothing. The database
            // type is read once here so that the hot path is a boolean test.
            IsCityDatabase = databaseType.Contains("City", StringComparison.Ordinal);
        }

        internal DatabaseReader Reader { get; }

        internal FileVersion Version { get; }

        internal bool IsCityDatabase { get; }

        public void Dispose() => Reader.Dispose();
    }
}
