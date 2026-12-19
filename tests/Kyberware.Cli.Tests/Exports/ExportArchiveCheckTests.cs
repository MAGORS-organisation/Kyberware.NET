using System.IO.Compression;
using System.Text;

using Kyberware.Cli.Exports;
using Kyberware.Cli.Tests.Commands.Export;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Exports;

public sealed class ExportArchiveCheckTests
{
    private const string Expands = " expands far more than exported data can, so it was not checked.";

    [Fact]
    public async Task The_server_layout_passes_with_its_rows_in_archive_order()
    {
        using ScratchDirectory scratch = new();
        string path = Write(scratch, ExportArchives.Server());
        List<string> verbose = [];

        ExportArchive archive = await ExportArchiveCheck.RunAsync(path, verbose.Add, TestContext.Current.CancellationToken);

        Assert.Equal(
            ExportArchives.ServerRows.Select(entry => (entry.Name, (long)entry.Rows)).ToArray(),
            archive.Entries.Select(entry => (entry.Name, entry.Rows)).ToArray());
        Assert.Equal("1.0", archive.Manifest.SchemaVersion);
        Assert.Equal("acme", archive.Manifest.TenantSlug);
        Assert.Equal(Guid.Parse(ExportArchives.TenantId), archive.Manifest.TenantId);
        Assert.Equal(1204L, archive.Manifest.Counts["links.ndjson"]);
        Assert.Equal(ExportArchives.ServerOmissions, archive.Manifest.Omissions);
        Assert.Empty(verbose);
    }

    [Theory]
    [InlineData("not a zip", ExportArchiveCheck.NotZip)]
    [InlineData("empty", ExportArchiveCheck.NotZip)]
    [InlineData("no manifest", ExportArchiveCheck.ManifestNotLast)]
    [InlineData("manifest first", ExportArchiveCheck.ManifestNotLast)]
    [InlineData("manifest unreadable", ExportArchiveCheck.ManifestUnreadable)]
    [InlineData("manifest too large", ExportArchiveCheck.ManifestUnreadable)]
    [InlineData("count mismatch", "links.ndjson holds 3 rows, but manifest.json counts 2.")]
    [InlineData("counted entry missing", "audit_log.ndjson is missing, but manifest.json counts 5 rows for it.")]
    [InlineData("expands too far", "installs.ndjson" + Expands)]
    public async Task Each_fault_is_named_in_the_failure(string fault, string problem)
    {
        using ScratchDirectory scratch = new();
        string path = Write(scratch, ExportArchives.Broken(fault));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal([ExportArchiveCheck.FailedMessage, problem], error.Message.Split('\n'));
        Assert.Equal(
            "Run `kyberware export` again. If the check fails again, the server's log for this export names the cause.",
            error.Hint);
    }

    [Fact]
    public async Task More_than_five_problems_are_counted_after_the_fifth()
    {
        using ScratchDirectory scratch = new();
        string path = Write(scratch, ExportArchives.Broken("seven problems"));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken));

        Assert.Equal(
            [
                ExportArchiveCheck.FailedMessage,
                "t1.ndjson holds 1 rows, but manifest.json counts 100.",
                "t2.ndjson holds 2 rows, but manifest.json counts 100.",
                "t3.ndjson holds 3 rows, but manifest.json counts 100.",
                "t4.ndjson holds 4 rows, but manifest.json counts 100.",
                "t5.ndjson holds 5 rows, but manifest.json counts 100.",
                "and 2 more.",
            ],
            error.Message.Split('\n'));
    }

    [Fact]
    public async Task Overlapping_entries_stop_the_check_once_their_sum_expands_too_far()
    {
        using ScratchDirectory scratch = new();
        byte[] bytes = ExportArchives.Broken("overlapping entries");
        string path = Write(scratch, bytes);

        // Each entry stays below the bound of its own; only their sum passes it.
        using MemoryStream stream = new(bytes);
        await using (ZipArchive archive = await ZipArchive.CreateAsync(
            stream,
            ZipArchiveMode.Read,
            leaveOpen: true,
            entryNameEncoding: null,
            TestContext.Current.CancellationToken))
        {
            List<ZipArchiveEntry> parts = [.. archive.Entries.Where(entry => entry.FullName.StartsWith("part", StringComparison.Ordinal))];
            Assert.All(parts, entry => Assert.True(entry.Length < ExportArchiveCheck.MaxExpansion * entry.CompressedLength));
            Assert.True(parts.Sum(entry => entry.Length) > ExportArchiveCheck.MaxExpansion * (long)bytes.Length);
        }

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken));

        string[] lines = error.Message.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("part", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(".ndjson" + Expands, lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_without_a_count_passes_with_a_verbose_line()
    {
        using ScratchDirectory scratch = new();
        string path = Write(
            scratch,
            ExportArchives.WithEntries([("links.ndjson", ExportArchives.Rows(2)), ("extra.ndjson", ExportArchives.Rows(1))], ExportArchives.Counts(("links.ndjson", 2))));
        List<string> verbose = [];

        ExportArchive archive = await ExportArchiveCheck.RunAsync(path, verbose.Add, TestContext.Current.CancellationToken);

        Assert.Equal(["extra.ndjson has no row count in manifest.json, so it was not checked."], verbose);
        Assert.Equal(1L, archive.Entries.Single(entry => entry.Name == "extra.ndjson").Rows);
    }

    [Theory]
    [InlineData("a\nb", 2)]
    [InlineData("a\nb\n", 2)]
    [InlineData("a\r\nb\r\n", 2)]
    [InlineData("", 0)]
    [InlineData("\n", 1)]
    [InlineData("one row without a line feed", 1)]
    public async Task Rows_are_the_line_feeds_and_a_last_line_without_one(string content, int rows)
    {
        using ScratchDirectory scratch = new();
        string path = Write(
            scratch,
            ExportArchives.WithEntries([("links.ndjson", Encoding.UTF8.GetBytes(content))], ExportArchives.Counts(("links.ndjson", rows))));

        ExportArchive archive = await ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken);

        Assert.Equal((long)rows, Assert.Single(archive.Entries).Rows);
    }

    [Fact]
    public async Task Empty_tables_have_no_rows_and_pass()
    {
        using ScratchDirectory scratch = new();
        string path = Write(
            scratch,
            ExportArchives.WithEntries(
                [("abuse_reports.ndjson", Array.Empty<byte>()), ("audit_log.ndjson", Array.Empty<byte>())],
                ExportArchives.Counts(("abuse_reports.ndjson", 0), ("audit_log.ndjson", 0))));

        ExportArchive archive = await ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken);

        Assert.All(archive.Entries, entry => Assert.Equal(0L, entry.Rows));
    }

    [Fact]
    public async Task Another_layout_is_checked_all_the_same()
    {
        using ScratchDirectory scratch = new();
        string path = Write(scratch, ExportArchives.Server(schemaVersion: "2.0"));

        ExportArchive archive = await ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken);

        Assert.Equal("2.0", archive.Manifest.SchemaVersion);
        Assert.Equal(11, archive.Entries.Count);
    }

    [Fact]
    public async Task A_manifest_without_its_counts_cannot_be_read()
    {
        using ScratchDirectory scratch = new();
        byte[] manifest = Encoding.UTF8.GetBytes(
            "{\"schema_version\":\"1.0\",\"tenant_id\":\"" + ExportArchives.TenantId + "\",\"tenant_slug\":\"acme\","
                + "\"generated_at\":\"2026-12-05T17:12:03+00:00\",\"producer\":\"Kyberware\",\"counts\":null,\"omissions\":[]}");
        string path = Write(scratch, ExportArchives.Zip([("links.ndjson", ExportArchives.Rows(1)), ("manifest.json", manifest)]));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ExportArchiveCheck.RunAsync(path, null, TestContext.Current.CancellationToken));

        Assert.Equal([ExportArchiveCheck.FailedMessage, ExportArchiveCheck.ManifestUnreadable], error.Message.Split('\n'));
    }

    [Fact]
    public async Task Cancellation_passes_through()
    {
        using ScratchDirectory scratch = new();
        string path = Write(scratch, ExportArchives.Server());
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExportArchiveCheck.RunAsync(path, null, cancelled.Token));
    }

    private static string Write(ScratchDirectory scratch, byte[] bytes)
    {
        string path = Path.Combine(scratch.FullPath, "export.zip.tmp");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
