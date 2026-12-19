using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text.Json;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Exports;

/// <summary>
/// Checks a downloaded export before it replaces anything: it opens as a ZIP archive, its last file is
/// <c>manifest.json</c>, which the server writes only when every table was written, the manifest can be read,
/// and every file holds as many rows as the manifest counts.
/// </summary>
/// <remarks>
/// <para>
/// The server writes the archive while it reads the rows, so a failure after the first byte cannot become a
/// problem document; a proxy that ends such a response cleanly hands over a ZIP that opens but lacks its
/// manifest. Rows are counted as <c>\n</c> bytes, streamed in blocks and never held in memory, so the count
/// does not depend on line endings or encodings.
/// </para>
/// <para>
/// A hostile or broken server could send an archive that expands without end (a ZIP bomb) and keep the check
/// busy for hours. The bytes actually decompressed are counted while streaming; past
/// <see cref="MaxExpansion"/> times an entry's compressed length, or past that many times the archive's length
/// over all entries (entries that overlap), the check stops. Exported rows carry ids and timestamps that differ
/// from row to row, so real entries stay far below that ratio; the length an entry declares is not trusted.
/// </para>
/// </remarks>
internal static class ExportArchiveCheck
{
    /// <summary>The name of the manifest, the last file of every complete archive.</summary>
    public const string ManifestName = "manifest.json";

    /// <summary>The export layout this CLI knows.</summary>
    public const string KnownSchemaVersion = "1.0";

    /// <summary>The largest manifest the check reads.</summary>
    public const long MaxManifestBytes = 1024 * 1024;

    /// <summary>The most problems the failure lists; the rest are counted.</summary>
    public const int MaxProblems = 5;

    /// <summary>The most bytes an entry may expand to per compressed byte, per entry and over all entries.</summary>
    public const int MaxExpansion = 200;

    /// <summary>The first line of the failure.</summary>
    public const string FailedMessage = "The exported archive failed its check, so nothing was saved.";

    /// <summary>The hint of the failure.</summary>
    public const string FailedHint =
        "Run `kyberware export` again. If the check fails again, the server's log for this export names the cause.";

    /// <summary>The problem of a file that is not a readable ZIP archive.</summary>
    public const string NotZip = "It is not a ZIP file that can be read.";

    /// <summary>The problem of an archive whose last file is not the manifest.</summary>
    public const string ManifestNotLast =
        "Its manifest.json is missing or not its last file, so the server did not finish the export.";

    /// <summary>The problem of a manifest that cannot be read.</summary>
    public const string ManifestUnreadable = "Its manifest.json cannot be read.";

    /// <summary>The size of the blocks an entry is read in.</summary>
    private const int BlockSize = 81_920;

    /// <summary>Checks an archive.</summary>
    /// <param name="path">The full path of the downloaded file.</param>
    /// <param name="verbose">
    /// Receives the <c>--verbose</c> lines, for example of an entry without a count; or <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The manifest and the entries with their rows.</returns>
    /// <exception cref="CliException">
    /// The archive failed its check: <see cref="FailedMessage"/>, then one line per problem (at most
    /// <see cref="MaxProblems"/>, then <c>and &lt;k&gt; more.</c>), with <see cref="FailedHint"/> and exit code
    /// <see cref="ExitCodes.InvalidData"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ExportArchive> RunAsync(string path, Action<string>? verbose, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        FileStream file = new(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous,
        });
        await using (file)
        {
            long length = file.Length;
            if (length == 0)
            {
                throw Failed([NotZip]);
            }

            try
            {
                ZipArchive archive = await ZipArchive.CreateAsync(
                    file,
                    ZipArchiveMode.Read,
                    leaveOpen: true,
                    entryNameEncoding: null,
                    cancellationToken);
                await using (archive)
                {
                    return await CheckAsync(archive, length, verbose, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                // A damaged archive, or an entry compressed with a method .NET cannot read.
                throw Failed([NotZip]);
            }
        }
    }

    /// <summary>Checks the files of an archive that opened.</summary>
    /// <param name="archive">The archive.</param>
    /// <param name="length">The length of the archive file, for the bound over all entries.</param>
    /// <param name="verbose">Receives the <c>--verbose</c> lines, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The manifest and the entries with their rows.</returns>
    /// <exception cref="CliException">The archive failed its check.</exception>
    /// <exception cref="InvalidDataException">The archive is damaged.</exception>
    private static async Task<ExportArchive> CheckAsync(
        ZipArchive archive,
        long length,
        Action<string>? verbose,
        CancellationToken cancellationToken)
    {
        ReadOnlyCollection<ZipArchiveEntry> entries = archive.Entries;
        if (entries.Count == 0 || !string.Equals(entries[^1].FullName, ManifestName, StringComparison.Ordinal))
        {
            throw Failed([ManifestNotLast]);
        }

        TenantExportManifest manifest = await ReadManifestAsync(entries[^1], cancellationToken)
            ?? throw Failed([ManifestUnreadable]);

        List<string> problems = [];
        List<ExportEntry> counted = [];
        long totalLimit = Limit(length);
        long total = 0;
        for (int i = 0; i < entries.Count - 1; i++)
        {
            ZipArchiveEntry entry = entries[i];
            string name = TerminalText.Reveal(entry.FullName);
            (long rows, long bytes, bool tooLarge) = await CountRowsAsync(entry, total, totalLimit, cancellationToken);
            total += bytes;
            if (tooLarge)
            {
                problems.Add(name + " expands far more than exported data can, so it was not checked.");
                throw Failed(problems);
            }

            counted.Add(new ExportEntry(entry.FullName, rows));
            if (!manifest.Counts.TryGetValue(entry.FullName, out long expected))
            {
                verbose?.Invoke(name + " has no row count in manifest.json, so it was not checked.");
            }
            else if (expected != rows)
            {
                problems.Add(
                    name + " holds " + DisplayFormat.Count(rows) + " rows, but manifest.json counts " + DisplayFormat.Count(expected)
                        + ".");
            }
        }

        foreach (KeyValuePair<string, long> count in manifest.Counts)
        {
            if (!counted.Any(entry => string.Equals(entry.Name, count.Key, StringComparison.Ordinal)))
            {
                problems.Add(
                    TerminalText.Reveal(count.Key) + " is missing, but manifest.json counts " + DisplayFormat.Count(count.Value)
                        + " rows for it.");
            }
        }

        if (problems.Count > 0)
        {
            throw Failed(problems);
        }

        return new ExportArchive(manifest, counted);
    }

    /// <summary>
    /// Reads the manifest, at most <see cref="MaxManifestBytes"/>, with the wire options of the API
    /// (<see cref="KyberwareJson.Default"/>: snake_case, case-sensitive; the file names in <c>counts</c> keep their spelling).
    /// </summary>
    /// <param name="entry">The manifest entry.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The manifest, or <see langword="null"/> when it is too large or cannot be read.</returns>
    /// <exception cref="InvalidDataException">The archive is damaged.</exception>
    private static async Task<TenantExportManifest?> ReadManifestAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaxManifestBytes + 1];
        int filled = 0;
        Stream stream = await entry.OpenAsync(cancellationToken);
        await using (stream)
        {
            while (filled < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(filled), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                filled += read;
            }
        }

        if (filled > MaxManifestBytes)
        {
            return null;
        }

        TenantExportManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<TenantExportManifest>(buffer.AsSpan(0, filled), KyberwareJson.Default);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }

        // Members the server always writes; a null in their place is a manifest this CLI cannot read.
        if (manifest?.SchemaVersion is null
            || manifest.TenantSlug is null
            || manifest.Counts is null
            || manifest.Omissions is null
            || manifest.Omissions.Any(omission => omission is null))
        {
            return null;
        }

        return manifest;
    }

    /// <summary>
    /// Counts the rows of an entry while streaming it, and stops once it expands past its own bound or past the
    /// bound over all entries.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="totalSoFar">The bytes the entries before it expanded to.</param>
    /// <param name="totalLimit">The bound over all entries.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The rows, the bytes read, and whether a bound was passed (then the rows are not complete).</returns>
    /// <exception cref="InvalidDataException">The archive is damaged.</exception>
    private static async Task<(long Rows, long Bytes, bool TooLarge)> CountRowsAsync(
        ZipArchiveEntry entry,
        long totalSoFar,
        long totalLimit,
        CancellationToken cancellationToken)
    {
        long entryLimit = Limit(entry.CompressedLength);
        byte[] block = new byte[BlockSize];
        long newlines = 0;
        long bytes = 0;
        byte last = (byte)'\n';
        Stream stream = await entry.OpenAsync(cancellationToken);
        await using (stream)
        {
            while (true)
            {
                int read = await stream.ReadAsync(block, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                bytes += read;
                if (bytes > entryLimit || totalSoFar + bytes > totalLimit)
                {
                    return (newlines, bytes, true);
                }

                newlines += CountNewlines(block, read);
                last = block[read - 1];
            }
        }

        long rows = bytes > 0 && last != (byte)'\n' ? newlines + 1 : newlines;
        return (rows, bytes, false);
    }

    /// <summary>Counts the <c>\n</c> bytes at the start of a block.</summary>
    /// <param name="block">The block.</param>
    /// <param name="length">How many bytes of the block were read.</param>
    /// <returns>The number of <c>\n</c> bytes.</returns>
    private static int CountNewlines(byte[] block, int length) => block.AsSpan(0, length).Count((byte)'\n');

    /// <summary>The bound of expanded bytes for a compressed length: <see cref="MaxExpansion"/> times it, without overflow.</summary>
    /// <param name="compressed">The compressed length.</param>
    /// <returns>The bound.</returns>
    private static long Limit(long compressed) =>
        compressed <= 0 ? 0 : compressed > long.MaxValue / MaxExpansion ? long.MaxValue : compressed * MaxExpansion;

    /// <summary>The failure of the check: <see cref="FailedMessage"/> and one line per problem.</summary>
    /// <param name="problems">The problems, in the order they were found.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    private static CliException Failed(List<string> problems)
    {
        List<string> lines = [FailedMessage, .. problems.Take(MaxProblems)];
        if (problems.Count > MaxProblems)
        {
            lines.Add("and " + DisplayFormat.Count(problems.Count - MaxProblems) + " more.");
        }

        return new CliException(string.Join("\n", lines), ExitCodes.InvalidData, FailedHint);
    }
}
