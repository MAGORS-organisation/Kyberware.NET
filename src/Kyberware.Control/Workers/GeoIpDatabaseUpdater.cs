using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

using Kyberware.Domain.Clients;

using Microsoft.Win32.SafeHandles;

namespace Kyberware.Control.Workers;

/// <summary>What one refresh of the GeoIP database did.</summary>
/// <param name="Installed">Whether a new database was installed.</param>
/// <param name="Bytes">Size of the download in bytes, or zero when nothing was due.</param>
/// <param name="Summary">One sentence for the log.</param>
public readonly record struct GeoIpUpdateResult(bool Installed, long Bytes, string Summary);

/// <summary>
/// Downloads the GeoIP database, checks it and puts it where the edge node reads it.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <see cref="GeoIpUpdateWorker"/>, which only owns the schedule and the leader lock, so
/// that everything that can go wrong with a download is testable without a database and a timer.
/// </para>
/// <para>
/// The installed file changes in one step or not at all. Every intermediate file lives in a directory
/// of its own beside the database, because a rename is atomic only inside one file system; a refresh
/// that fails removes this directory and leaves the installed database as it was.
/// </para>
/// </remarks>
public sealed class GeoIpDatabaseUpdater
{
    /// <summary>Name of the outbound client used for the download.</summary>
    public const string HttpClientName = "kyberware-geoip";

    /// <summary>Added to the name of the database for the file that says which source it came from.</summary>
    internal const string SourceSuffix = ".source";

    /// <summary>First characters of the name of a working directory.</summary>
    private const string WorkPrefix = ".geoip-";

    /// <summary>How many redirects are followed. MaxMind needs one.</summary>
    private const int MaxRedirects = 5;

    /// <summary>How much of a checksum file is read, in bytes. Only its first value counts.</summary>
    private const int MaxChecksumBytes = 4096;

    /// <summary>Where a tar header carries its format name.</summary>
    private const int TarMagicOffset = 257;

    /// <summary>A working directory this old belongs to a process that was stopped.</summary>
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromHours(2);

    /// <summary>First bytes of a gzip stream.</summary>
    private static readonly byte[] GzipMagic = [0x1F, 0x8B];

    /// <summary>Format name in the header of a tar archive.</summary>
    private static readonly byte[] TarMagic = [.. "ustar"u8];

    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the updater.</summary>
    /// <param name="clients">Factory of the outbound client.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public GeoIpDatabaseUpdater(IHttpClientFactory clients, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _clients = clients;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Installs a new database when the installed one is missing, as old as the interval, or from another
    /// source.
    /// </summary>
    /// <param name="options">The source, the destination and the limits.</param>
    /// <param name="cancellationToken">Cancelled at shutdown.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <para>
    /// The age of the file decides, not a timer, because a timer starts again with every restart of the
    /// process: a control plane that is deployed once a week would never refresh a weekly database, and
    /// one that restarts in a loop would use up the downloads that the provider allows for a day. An
    /// operator who changes the URL, for example to the City edition, does not wait for the interval.
    /// </para>
    /// <para>
    /// The worker calls this at fixed times (<see cref="GeoIpUpdateWorkerOptions.PassInterval"/>), and the
    /// call that is nearest to the interval downloads the file. The first call after the interval would be
    /// too late. A download takes some seconds, so at the next fixed time the file is always a little
    /// younger than the interval, and an hourly refresh would download it every two hours.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The refresh failed; the message says why.</exception>
    /// <exception cref="HttpRequestException">The source could not be reached, or its address is not permitted.</exception>
    /// <exception cref="TimeoutException">The refresh took longer than the configured limit.</exception>
    public async Task<GeoIpUpdateResult> UpdateAsync(
        GeoIpUpdateWorkerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DownloadUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DatabasePath);

        string destination = Path.GetFullPath(options.DatabasePath);
        string sourceFile = destination + SourceSuffix;
        string source = SourceOf(options.DownloadUrl);
        TimeSpan interval = options.Interval;

        if (File.Exists(destination)
            && File.Exists(sourceFile)
            && string.Equals(await File.ReadAllTextAsync(sourceFile, cancellationToken), source, StringComparison.Ordinal))
        {
            // Duration, because the clock of a file server can be a little ahead of this one.
            TimeSpan age = (_timeProvider.GetUtcNow() - File.GetLastWriteTimeUtc(destination)).Duration();

            if (age < interval - (options.PassInterval / 2))
            {
                return new GeoIpUpdateResult(false, 0, string.Create(
                    CultureInfo.InvariantCulture,
                    $"the database is {age.TotalDays:F1} days old; it is downloaded again after {interval.TotalDays:F1} days."));
            }
        }

        // One limit for the whole refresh. The timeout of an HttpClient ends when the headers arrive,
        // so a source that stops in the middle of the body would hold the leader lock for ever.
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(options.TimeoutSeconds), _timeProvider);
        using CancellationTokenSource bounded =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);

        string work = CreateWorkDirectory(Path.GetDirectoryName(destination)!);

        try
        {
            string download = Path.Combine(work, "download");

            // The checksum first: a wrong licence key then fails on a small request, and not on one that
            // counts as a download.
            byte[]? expected = string.IsNullOrWhiteSpace(options.ChecksumUrl)
                ? null
                : await ReadChecksumAsync(new Uri(options.ChecksumUrl), options, bounded.Token);

            (long bytes, byte[] actual) =
                await DownloadAsync(new Uri(options.DownloadUrl), download, options, bounded.Token);

            if (expected is not null && !expected.AsSpan().SequenceEqual(actual))
            {
                throw new InvalidOperationException(
                    "The SHA-256 of the GeoIP download is not the one in the checksum file; an installed database stays in use.");
            }

            string database = await UnpackAsync(download, options.MaxDownloadBytes, bounded.Token);

            FlushToDisk(database);

            // Atomic: a reader opens either the previous database or the new one, never a part of a file.
            File.Move(database, destination, overwrite: true);

            // Last: without it, or with the name of another source, the next pass only downloads again. Not
            // cancelled anymore: the new database is installed, and an error would say that it is not.
            await File.WriteAllTextAsync(sourceFile, source, CancellationToken.None);

            return new GeoIpUpdateResult(true, bytes, string.Create(
                CultureInfo.InvariantCulture,
                $"{bytes} bytes downloaded, {(expected is null ? "without a checksum" : "SHA-256 correct")}, installed as {destination}."));
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(
                CultureInfo.InvariantCulture,
                $"The GeoIP refresh did not finish in {options.TimeoutSeconds} seconds; an installed database stays in use."));
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    /// <summary>
    /// Turns a download into a database file that is safe to put where the edge node reads it.
    /// </summary>
    /// <param name="downloaded">The download: a database, or a database in a <c>.gz</c> or <c>.tar.gz</c> file.</param>
    /// <param name="maxBytes">Largest size of the content after it is unpacked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The path of the database file, beside the download.</returns>
    /// <remarks>
    /// MaxMind serves a <c>.tar.gz</c> with the <c>.mmdb</c> inside a dated directory, a server in trouble
    /// answers 200 with an HTML page, and an operator can name the URL of an ASN edition. Each of them moved
    /// over the installed file would replace a working database with something the edge node cannot use.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The download is damaged or too large, or it contains no database with countries.
    /// </exception>
    internal static async Task<string> UnpackAsync(string downloaded, long maxBytes, CancellationToken cancellationToken)
    {
        string candidate = downloaded;

        try
        {
            if (await HasBytesAsync(candidate, 0, GzipMagic, cancellationToken))
            {
                candidate = downloaded + ".unpacked";

                await using FileStream compressed = OpenRead(downloaded);
                await using GZipStream content = new(compressed, CompressionMode.Decompress);
                await using FileStream unpacked = OpenWrite(candidate);

                // The limit counts what comes out, so a small archive cannot fill the volume.
                _ = await CopyAsync(content, unpacked, hash: null, maxBytes, cancellationToken);
            }

            if (await HasBytesAsync(candidate, TarMagicOffset, TarMagic, cancellationToken))
            {
                string archive = candidate;
                candidate = downloaded + ".mmdb";

                await ExtractDatabaseAsync(archive, candidate, maxBytes, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            // Without a checksum file, this is where a damaged download shows up.
            throw new InvalidOperationException(
                "The GeoIP download cannot be unpacked; an installed database stays in use.",
                exception);
        }

        if (!GeoIpDatabaseFormat.TryReadEdition(await ReadEndAsync(candidate, cancellationToken), out string? edition))
        {
            throw new InvalidOperationException(
                "The GeoIP download is not a MaxMind database; an installed database stays in use.");
        }

        if (edition is not null && !GeoIpDatabaseFormat.HasCountries(edition))
        {
            throw new InvalidOperationException(
                "The GeoIP download is not a City or a Country edition; an installed database stays in use.");
        }

        return candidate;
    }

    /// <summary>Identifies a source without its URL, because the URL of a mirror can contain a credential.</summary>
    /// <param name="downloadUrl">The configured URL.</param>
    /// <returns>The SHA-256 of the URL.</returns>
    internal static string SourceOf(string downloadUrl) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(downloadUrl)));

    /// <summary>Reads the SHA-256 at the start of a checksum file, as <c>sha256sum</c> writes it.</summary>
    /// <param name="text">The content of the file.</param>
    /// <returns>The 32 bytes, or <see langword="null"/> when the text starts with something else.</returns>
    internal static byte[]? ParseChecksum(string text)
    {
        string first = text.Split([' ', '\t', '\r', '\n'], 2, StringSplitOptions.TrimEntries)[0];

        return first.Length == SHA256.HashSizeInBytes * 2 && first.All(char.IsAsciiHexDigit)
            ? Convert.FromHexString(first)
            : null;
    }

    private async Task<byte[]> ReadChecksumAsync(
        Uri source,
        GeoIpUpdateWorkerOptions options,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await GetAsync(source, options, cancellationToken);
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);

        byte[] start = new byte[MaxChecksumBytes];
        int read = await body.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);

        return ParseChecksum(Encoding.ASCII.GetString(start, 0, read))
            ?? throw new InvalidOperationException("The GeoIP checksum file does not start with a SHA-256 value.");
    }

    private async Task<(long Bytes, byte[] Sha256)> DownloadAsync(
        Uri source,
        string path,
        GeoIpUpdateWorkerOptions options,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await GetAsync(source, options, cancellationToken);

        if (response.Content.Headers.ContentLength > options.MaxDownloadBytes)
        {
            throw TooLarge(options.MaxDownloadBytes);
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using FileStream file = OpenWrite(path);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        long bytes = await CopyAsync(body, file, hash, options.MaxDownloadBytes, cancellationToken);

        return (bytes, hash.GetHashAndReset());
    }

    /// <summary>Sends the request and follows redirects.</summary>
    /// <remarks>
    /// The handler does not follow redirects itself (<c>PublicEndpointGuard</c>), and MaxMind answers
    /// every download with one. A hop to another host opens another connection, so the guard judges each
    /// address. The credential goes only to the host that the operator named: the redirect of MaxMind
    /// points to a signed URL on a storage host, which refuses a request with a second credential.
    /// </remarks>
    private async Task<HttpResponseMessage> GetAsync(
        Uri source,
        GeoIpUpdateWorkerOptions options,
        CancellationToken cancellationToken)
    {
        HttpClient client = _clients.CreateClient(HttpClientName);
        Uri address = source;

        for (int redirects = 0; ; redirects++)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, address);

            if (!string.IsNullOrWhiteSpace(options.AccountId) && IsSameServer(address, source))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(options.AccountId + ":" + options.LicenseKey)));
            }

            HttpResponseMessage response =
                await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                // Only ever the host in a message: the query of a signed URL is a credential.
                if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                    || response.Headers.Location is not { } location)
                {
                    throw new InvalidOperationException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The GeoIP source {address.Host} answered {(int)response.StatusCode}."));
                }

                if (redirects == MaxRedirects)
                {
                    throw new InvalidOperationException($"The GeoIP source {address.Host} redirects without an end.");
                }

                Uri next = location.IsAbsoluteUri ? location : new Uri(address, location);

                if (!GeoIpUpdateWorkerOptions.IsPermittedSource(next, options.AllowPrivateSource))
                {
                    throw new InvalidOperationException(
                        $"The GeoIP source {address.Host} redirects to an address that is not a permitted https URL.");
                }

                address = next;
            }
        }
    }

    private static bool IsSameServer(Uri left, Uri right) =>
        Uri.Compare(left, right, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Copies a stream and refuses to exceed the limit, whatever length the source declared.</summary>
    private static async Task<long> CopyAsync(
        Stream source,
        Stream destination,
        IncrementalHash? hash,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;

        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;

            if (total > maxBytes)
            {
                throw TooLarge(maxBytes);
            }

            hash?.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return total;
    }

    /// <summary>Copies the first <c>.mmdb</c> entry of a tar archive to a file.</summary>
    /// <remarks>
    /// The entry name is only matched, never used as a path, so an archive cannot choose where it is
    /// written. The size of the archive does not limit the size of an entry: the reader fills the holes of
    /// a sparse file with zero bytes.
    /// </remarks>
    private static async Task ExtractDatabaseAsync(
        string archivePath,
        string destinationPath,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        await using FileStream archive = OpenRead(archivePath);
        await using TarReader tar = new(archive);

        while (await tar.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
        {
            if (entry.DataStream is null
                || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                || !entry.Name.EndsWith(".mmdb", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            await using FileStream output = OpenWrite(destinationPath);
            _ = await CopyAsync(entry.DataStream, output, hash: null, maxBytes, cancellationToken);

            return;
        }

        throw new InvalidOperationException("The GeoIP archive contains no .mmdb file.");
    }

    private static async Task<bool> HasBytesAsync(
        string path,
        int offset,
        byte[] expected,
        CancellationToken cancellationToken)
    {
        await using FileStream file = OpenRead(path);

        file.Position = offset;
        byte[] found = new byte[expected.Length];
        int read = await file.ReadAtLeastAsync(found, found.Length, throwOnEndOfStream: false, cancellationToken);

        return read == expected.Length && found.AsSpan().SequenceEqual(expected);
    }

    /// <summary>Reads the part of a file in which a database has its metadata.</summary>
    private static async Task<byte[]> ReadEndAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream file = OpenRead(path);

        byte[] end = new byte[(int)Math.Min(file.Length, GeoIpDatabaseFormat.MaxMetadataBytes)];
        file.Seek(-end.Length, SeekOrigin.End);
        await file.ReadExactlyAsync(end, cancellationToken);

        return end;
    }

    /// <summary>Writes the content to the disk before the file gets its final name.</summary>
    private static void FlushToDisk(string path)
    {
        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);
        RandomAccess.FlushToDisk(handle);
    }

    private string CreateWorkDirectory(string directory)
    {
        try
        {
            _ = Directory.CreateDirectory(directory);
            RemoveLeftovers(directory);

            return Directory.CreateDirectory(Path.Combine(directory, WorkPrefix + Guid.NewGuid().ToString("N"))).FullName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The control plane cannot write to {directory}. Mount a volume there that the user of this process can write to.",
                exception);
        }
    }

    /// <summary>Removes the working directories of processes that were stopped during a refresh.</summary>
    private void RemoveLeftovers(string directory)
    {
        DateTime oldest = _timeProvider.GetUtcNow().UtcDateTime - LeftoverAge;

        foreach (string leftover in Directory.EnumerateDirectories(directory, WorkPrefix + "*"))
        {
            if (Directory.GetLastWriteTimeUtc(leftover) < oldest)
            {
                TryDeleteDirectory(leftover);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Explicit default: the directory stays, and a later refresh removes it. Its name starts with
            // a dot and nothing reads it; an error here would hide the one worth reporting.
        }
    }

    private static InvalidOperationException TooLarge(long maxBytes) => new(string.Create(
        CultureInfo.InvariantCulture,
        $"The GeoIP download has more than the permitted {maxBytes} bytes (MaxDownloadBytes); an installed database stays in use."));

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);

    private static FileStream OpenWrite(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);
}
