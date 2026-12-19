using System.Globalization;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The report of <c>kyberware links import</c>: NDJSON, one <see cref="ImportRowResult"/> per row of the
/// input. Written at the end of every import that asked for one, stopped or not, and read back by
/// <c>--resume</c> to skip the rows an earlier run created.
/// </summary>
internal static class ImportReport
{
    /// <summary>The largest report <c>--resume</c> reads.</summary>
    public const long MaxReportBytes = 256L * 1024 * 1024;

    /// <summary>The most default report names tried, the plain one included, before the report is given up.</summary>
    public const int MaxDefaultNames = 100;

    /// <summary>
    /// The file a stopped import, or one with unknown results, writes its report to when no
    /// <c>--report</c> was given: <c>kyberware-import-&lt;UTC yyyyMMdd-HHmmss&gt;.ndjson</c> in the current
    /// directory. When that name is taken, <see cref="DefaultPath(DateTimeOffset, int)"/> numbers it.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <returns>The file name.</returns>
    public static string DefaultPath(DateTimeOffset now) => DefaultPath(now, 1);

    /// <summary>
    /// The default report file with a number: the first is <see cref="DefaultPath(DateTimeOffset)"/>,
    /// the next ones <c>kyberware-import-&lt;UTC yyyyMMdd-HHmmss&gt;-2.ndjson</c>, <c>-3</c> and so on, for
    /// when another import that stopped in the same second already holds the name.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <param name="number">The number of the name, from 1.</param>
    /// <returns>The file name.</returns>
    public static string DefaultPath(DateTimeOffset now, int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);

        string stamp = now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return number == 1
            ? "kyberware-import-" + stamp + ".ndjson"
            : "kyberware-import-" + stamp + "-" + number.ToString(CultureInfo.InvariantCulture) + ".ndjson";
    }

    /// <summary>Whether two paths name the same file, compared in full and, on Windows and macOS, ignoring case.</summary>
    /// <param name="left">A path as typed.</param>
    /// <param name="right">Another path as typed.</param>
    /// <returns><see langword="true"/> for the same file.</returns>
    public static bool SamePath(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    /// <summary>The report as bytes: one compact JSON object per line, each line ending in <c>\n</c>.</summary>
    /// <param name="results">The results, in row order.</param>
    /// <returns>The UTF-8 bytes, without a byte order mark.</returns>
    public static byte[] Serialize(IEnumerable<ImportRowResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        StringBuilder text = new();
        foreach (ImportRowResult result in results)
        {
            text.Append(JsonSerializer.Serialize(result, KyberwareJson.Default)).Append('\n');
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text.ToString());
    }

    /// <summary>Writes a report through a temporary file that is then moved into place.</summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="results">The results, in row order.</param>
    /// <param name="overwrite">Whether an existing file may be replaced.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the report is in place.</returns>
    /// <exception cref="CliException">The file cannot be written, or exists and may not be replaced.</exception>
    public static Task WriteAsync(string path, IEnumerable<ImportRowResult> results, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        return LocalFiles.WriteBytesAsync(path, Serialize(results), overwrite, cancellationToken);
    }

    /// <summary>Reads the report of an earlier run.</summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="stdin">Opens standard input, for <c>-</c>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The results by <c>ref</c>; a <c>ref</c> listed twice keeps its last result.</returns>
    /// <exception cref="CliException">
    /// The file cannot be read, or it holds anything but report lines: <c>&lt;path&gt; is not an import
    /// report.</c> (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static async Task<Dictionary<string, ImportRowResult>> ReadAsync(string path, Func<Stream> stdin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(stdin);

        string text = await LocalFiles.ReadTextAsync(path, stdin, MaxReportBytes, cancellationToken);
        Dictionary<string, ImportRowResult> results = new(StringComparer.Ordinal);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ImportRowResult? result;
            try
            {
                result = JsonSerializer.Deserialize<ImportRowResult>(line, KyberwareJson.Default);
            }
            catch (JsonException ex)
            {
                throw NotAReport(path, ex);
            }

            if (result is null || string.IsNullOrEmpty(result.Ref) || !ImportRowResult.IsStatus(result.Status) || result.Row < 1)
            {
                throw NotAReport(path, null);
            }

            results[result.Ref] = result;
        }

        return results.Count > 0 ? results : throw NotAReport(path, null);
    }

    /// <summary>The failure for a file that is not a report.</summary>
    /// <param name="path">The path as typed.</param>
    /// <param name="cause">The parse failure, or <see langword="null"/>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException NotAReport(string path, Exception? cause) =>
        new(path + " is not an import report.", ExitCodes.Usage, "Name a report that an earlier `kyberware links import` wrote.", cause);
}
