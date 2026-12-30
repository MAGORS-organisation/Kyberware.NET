using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands.Workspaces;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Export;

public sealed class ExportCommandTests
{
    private const string ZipMediaType = "application/zip";

    private const string CheckFailed = "✗ The exported archive failed its check, so nothing was saved.";

    private const string CheckHint =
        "  Run `kyberware export` again. If the check fails again, the server's log for this export names the cause.";

    private const string NotInTheArchive =
        "· Not in the archive: API key hashes, SDK keys, revoked API keys, webhook signing secrets, webhook delivery history,"
        + " quarantined links, link version history, domain check history, the account hashes of app users, the instance operator's"
        + " ids in the audit log, SDK events (conversions and other app events), login hints, claim codes and signing keys.";

    private const string RawClicks =
        "· The raw clicks are not in it either; `kyberware stats export` saves reports of them as CSV.";

    private const string ExportRefusal =
        "✗ This API key may not export the workspace: that needs an owner key with the keys:write scope.";

    /// <summary>The <c>Rows in the archive</c> section of <see cref="ExportArchives.Server"/>.</summary>
    private static readonly string[] Summary =
    [
        string.Empty,
        "Rows in the archive",
        Row("Workspace", "1"),
        Row("Domains", "2"),
        Row("Apps", "2"),
        Row("Templates", "3"),
        Row("Links", "1,204"),
        Row("Webhooks", "1"),
        Row("API keys", "4"),
        Row("Installs", "1,833"),
        Row("Attributions", "912"),
        Row("Abuse reports", "0"),
        Row("Audit log", "2,511"),
    ];

    [Fact]
    public async Task The_archive_is_saved_in_a_directory_under_the_server_s_name_and_summarized()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        string target = Path.Combine(folder, ExportArchives.SuggestedName);
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        Assert.Equal([Saved(target, body), .. Summary, NotInTheArchive, RawClicks], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Equal([target], Directory.GetFiles(folder));

        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ExportArchives.ExportPath, request.Uri.AbsolutePath);
        Assert.Equal(string.Empty, request.Uri.Query);
        Assert.Equal("application/zip, application/problem+json", request.Headers["Accept"]);
        Assert.False(request.Headers.ContainsKey("Idempotency-Key"));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_directory_with_a_trailing_slash_gets_the_server_s_name_and_json_carries_the_manifest_as_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder + "/", "--json");

        string target = folder + "/" + ExportArchives.SuggestedName;
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(["file", "bytes", "manifest"], result.AsObject().Select(member => member.Key).ToArray());
        Assert.Equal(target, (string?)result["file"]);
        Assert.Equal((long)body.Length, (long)result["bytes"]!);
        JsonNode manifest = result["manifest"]!;
        Assert.Equal("2.0", (string?)manifest["schema_version"]);
        Assert.Equal(ExportArchives.TenantId, (string?)manifest["tenant_id"]);
        Assert.Equal("acme", (string?)manifest["tenant_slug"]);
        Assert.Equal("Kyberware", (string?)manifest["producer"]);
        Assert.Equal(1204L, (long)manifest["counts"]!["links.ndjson"]!);
        Assert.Equal(11, manifest["counts"]!.AsObject().Count);
        Assert.Equal(
            ExportArchives.ServerOmissions,
            manifest["omissions"]!.AsArray().Select(omission => omission!.GetValue<string>()).ToArray());
        Assert.Equal([Saved(target, body)], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_one_row_per_file_in_archive_order()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string target = Path.Combine(Folder(cli), "nightly.zip");

        int exit = await cli.RunAsync("export", "-o", target, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(1 + ExportArchives.ServerRows.Length, lines.Length);
        Assert.Equal("file,entry,rows", lines[0]);
        for (int i = 0; i < ExportArchives.ServerRows.Length; i++)
        {
            (string name, int rows) = ExportArchives.ServerRows[i];
            Assert.Contains("nightly.zip", lines[i + 1], StringComparison.Ordinal);
            Assert.EndsWith("," + name + "," + rows.ToString(CultureInfo.InvariantCulture), lines[i + 1], StringComparison.Ordinal);
        }

        Assert.Equal([Saved(target, body)], cli.StderrLines);
    }

    [Fact]
    public async Task Without_o_the_archive_goes_into_the_current_directory_under_the_server_s_name()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        string name = "kyberware-export-" + Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture) + "-20261205171203.zip";
        string path = Path.Combine(Environment.CurrentDirectory, name);
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, name);

        try
        {
            int exit = await cli.RunAsync("export");

            Assert.Equal(ExitCodes.Success, exit);
            Assert.Equal(body, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal(Saved(name, body), cli.StdoutLines[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("git.cmd")]
    [InlineData("export.tar")]
    [InlineData(".hidden.zip")]
    [InlineData("back ups.zip")]
    public async Task A_missing_or_unsafe_name_falls_back_on_the_time_of_the_export(string? suggested)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, suggested);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        string target = Path.Combine(folder, ExportArchives.FallbackName);
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([target], Directory.GetFiles(folder));
        Assert.Equal(Saved(target, body), cli.StdoutLines[0]);
    }

    [Fact]
    public async Task An_existing_file_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName);
        string existing = Existing(cli);

        int exit = await cli.RunAsync("export", "-o", existing);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + existing + " already exists. Add --force to replace it."], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(existing, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Force_replaces_an_existing_file_with_an_archive_that_passed_its_check()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string existing = Existing(cli);

        int exit = await cli.RunAsync("export", "-o", existing, "--force");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, await File.ReadAllBytesAsync(existing, TestContext.Current.CancellationToken));
        Assert.Equal(Saved(existing, body), cli.StdoutLines[0]);
        Assert.Empty(TemporaryFiles(Path.GetDirectoryName(existing)!));
    }

    [Fact]
    public async Task A_file_in_a_missing_directory_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string missing = Path.Combine(cli.ScratchPath, "missing");
        string target = Path.Combine(missing, "nightly.zip");

        int exit = await cli.RunAsync("export", "-o", target);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Cannot write " + target + ": the directory " + Path.GetFullPath(missing) + " does not exist.",
                "  Save it under another name or in another folder with -o <file>.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_missing_directory_with_a_trailing_slash_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string missing = Path.Combine(cli.ScratchPath, "missing");

        int exit = await cli.RunAsync("export", "-o", missing + "/");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            "✗ Cannot write " + missing + "/: the directory " + Path.GetFullPath(missing) + " does not exist.",
            cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task A_windows_device_name_is_refused_on_windows_and_an_ordinary_file_elsewhere()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string target = Path.Combine(Folder(cli), "nul.zip");

        int exit = await cli.RunAsync("export", "-o", target);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(ExitCodes.Usage, exit);
            Assert.Equal(["✗ Cannot write " + target + ": nul is a reserved device name on Windows."], cli.StderrLines);
            Assert.Empty(cli.Requests);
        }
        else
        {
            Assert.Equal(ExitCodes.Success, exit);
            Assert.Equal(body, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("not a zip", "It is not a ZIP file that can be read.")]
    [InlineData("empty", "It is not a ZIP file that can be read.")]
    [InlineData("no manifest", "Its manifest.json is missing or not its last file, so the server did not finish the export.")]
    [InlineData("manifest first", "Its manifest.json is missing or not its last file, so the server did not finish the export.")]
    [InlineData("manifest unreadable", "Its manifest.json cannot be read.")]
    [InlineData("manifest too large", "Its manifest.json cannot be read.")]
    [InlineData("count mismatch", "links.ndjson holds 3 rows, but manifest.json counts 2.")]
    [InlineData("counted entry missing", "audit_log.ndjson is missing, but manifest.json counts 5 rows for it.")]
    [InlineData("expands too far", "installs.ndjson expands far more than exported data can, so it was not checked.")]
    public async Task An_archive_that_fails_its_check_saves_nothing_and_replaces_nothing(string fault, string problem)
    {
        (int fresh, int forced, string[] lines) = await FailCheckAsync(ExportArchives.Broken(fault));

        Assert.Equal(ExitCodes.InvalidData, fresh);
        Assert.Equal(ExitCodes.InvalidData, forced);
        Assert.Equal([CheckFailed, "  " + problem, CheckHint], lines);
    }

    [Fact]
    public async Task More_than_five_problems_are_counted_after_the_fifth()
    {
        (int fresh, _, string[] lines) = await FailCheckAsync(ExportArchives.Broken("seven problems"));

        Assert.Equal(ExitCodes.InvalidData, fresh);
        Assert.Equal(
            [
                CheckFailed,
                "  t1.ndjson holds 1 rows, but manifest.json counts 100.",
                "  t2.ndjson holds 2 rows, but manifest.json counts 100.",
                "  t3.ndjson holds 3 rows, but manifest.json counts 100.",
                "  t4.ndjson holds 4 rows, but manifest.json counts 100.",
                "  t5.ndjson holds 5 rows, but manifest.json counts 100.",
                "  and 2 more.",
                CheckHint,
            ],
            lines);
    }

    [Fact]
    public async Task Entries_that_overlap_stop_the_check_once_their_sum_expands_too_far()
    {
        (int fresh, int forced, string[] lines) = await FailCheckAsync(ExportArchives.Broken("overlapping entries"));

        Assert.Equal(ExitCodes.InvalidData, fresh);
        Assert.Equal(ExitCodes.InvalidData, forced);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("  part", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(".ndjson expands far more than exported data can, so it was not checked.", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_without_a_count_passes_with_a_verbose_line_and_a_last_row_without_a_line_feed_counts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.WithEntries(
            [("links.ndjson", Encoding.UTF8.GetBytes("{\"id\":1}\n{\"id\":2}")), ("extra.ndjson", ExportArchives.Rows(3))],
            ExportArchives.Counts(("links.ndjson", 2)));
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder, "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("extra.ndjson has no row count in manifest.json, so it was not checked.", cli.StderrLines);
        string[] lines = cli.StdoutLines;
        int heading = Array.IndexOf(lines, "Rows in the archive");
        Assert.True(heading > 0, cli.Stdout);
        Assert.Equal(["Links", "2"], WorkspaceJson.Cells(lines[heading + 1]));
        Assert.Equal(["extra.ndjson", "3"], WorkspaceJson.Cells(lines[heading + 2]));
    }

    [Fact]
    public async Task Another_export_layout_is_saved_with_a_warning_and_without_the_gaps_of_layout_2_0()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server(schemaVersion: "3.0");
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! The archive uses export layout 3.0; this CLI knows layout 2.0. Its row counts were checked all the same."],
            cli.StderrLines);
        Assert.Equal(
            [
                Saved(Path.Combine(folder, ExportArchives.SuggestedName), body),
                .. Summary,
                NotInTheArchive,
                RawClicks,
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_gap_that_the_manifest_does_not_name_is_named_too()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server(
            omissions: [.. ExportArchives.FewerOmissions, "sdk_events: the app events the SDKs report are not exported."]);
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);

        int exit = await cli.RunAsync("export", "-o", Folder(cli));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "· Not in the archive: API key hashes, SDK keys, webhook signing secrets, the account hashes of app users,"
                + " the instance operator's ids in the audit log, login hints, claim codes, signing keys, SDK events (conversions and"
                + " other app events), quarantined links, revoked API keys, webhook delivery history, link version history and domain"
                + " check history.",
            cli.StdoutLines);
    }

    [Fact]
    public async Task Without_the_omission_of_the_raw_clicks_their_line_is_left_out()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server(omissions: ["sdk_keys: omitted entirely."]);
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);

        int exit = await cli.RunAsync("export", "-o", Folder(cli));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(RawClicks, cli.StdoutLines);
        Assert.StartsWith("· Not in the archive: SDK keys, quarantined links, ", cli.StdoutLines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Standard_output_gets_the_bytes_unchecked()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Broken("no manifest");
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);

        int exit = await cli.RunAsync("export", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, cli.StdoutBytes.ToArray());
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_closed_standard_output_is_a_failure_of_its_own()
    {
        using CliHarness cli = new() { StdoutBytesFailure = () => new IOException("The pipe has been ended.") };
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName);

        int exit = await cli.RunAsync("export", "-o", "-");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot write the archive to standard output: The pipe has been ended.",
                "  Check that the program or file that receives the archive is still there.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Standard_output_cannot_be_combined_with_a_machine_format()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("export", "-o", "-", "--json");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            ["✗ -o - writes the archive to standard output, so it cannot be combined with --json or --output."],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Zip_bytes_never_go_to_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true };

        int exit = await cli.RunAsync("export", "-o", "-");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ ZIP bytes would garble the terminal. Save them with -o <file>."], cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Equal(0, cli.StdoutBytes.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task An_empty_file_name_is_refused_before_any_request(string file)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("export", "-o", file);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            ["✗ Name the file with -o, or leave -o out to save the archive under the server's file name."],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_file_another_program_holds_open_is_refused_with_force_before_any_request_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to replace a file another program holds open.");
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName);
        string existing = Existing(cli);

        int exit;
        using (FileStream holder = new(existing, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            exit = await cli.RunAsync("export", "-o", existing, "--force");
        }

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ " + existing + " is open in another program, so it cannot be replaced.",
                "  Close it there, or save under another name with -o <file>.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(existing, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_answer_that_is_not_a_zip_archive_saves_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(
            ExportArchives.ExportPath,
            Encoding.UTF8.GetBytes("<html><body>Sign in</body></html>"),
            "text/html; charset=utf-8");
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The server did not answer with a ZIP archive (it sent text/html).",
                "  Check the server address: it is the public address of the Kyberware control API, for example https://go.example.com.",
            ],
            cli.StderrLines);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task An_answer_without_a_content_type_saves_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            ExportArchives.ExportPath,
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ExportArchives.Server()) });
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The server did not answer with a ZIP archive (it sent no content type).", cli.StderrLines[0]);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task A_key_that_may_not_export_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerStatus(ExportArchives.ExportPath, HttpStatusCode.Forbidden);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ExportRefusal, WorkspaceJson.WhoamiHint], cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Empty(Directory.GetFiles(folder));
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task The_refusal_shows_the_refused_request_with_verbose()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerStatus(ExportArchives.ExportPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("export", "-o", Folder(cli), "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, ExportRefusal);
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith(
            "  The server answered GET " + ExportArchives.ExportPath + " with HTTP 403",
            lines[error + 1],
            StringComparison.Ordinal);
        Assert.Equal(WorkspaceJson.WhoamiHint, lines[error + 2]);
    }

    [Fact]
    public async Task A_workspace_the_server_no_longer_has_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Problem(
            cli,
            HttpMethod.Get,
            ExportArchives.ExportPath,
            HttpStatusCode.NotFound,
            "not-found",
            "The tenant does not exist.");

        int exit = await cli.RunAsync("export", "-o", Folder(cli));

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ The server no longer has the workspace of this key.", "  Check the sign-in with `kyberware whoami`."],
            cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    /// <summary>The server makes one archive of a workspace at a time, so the export of a colleague must not break this one.</summary>
    [Fact]
    public async Task An_export_waits_for_the_end_of_another_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        cli.AnswerSequence(
            HttpMethod.Get,
            ExportArchives.ExportPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(30)),
            () => CliHarness.DownloadResponse(body, ZipMediaType, ExportArchives.SuggestedName));
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([TimeSpan.FromSeconds(30)], cli.Delays);
        Assert.Equal(2, cli.Requests.Count);
        Assert.Equal(["application/zip, application/problem+json"], cli.Requests.Select(request => request.Headers["Accept"]).Distinct());
        cli.AssertBearerOnEveryRequest();
        Assert.Equal(
            body,
            await File.ReadAllBytesAsync(Path.Combine(folder, ExportArchives.SuggestedName), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_rate_limit_that_stays_ends_the_export()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            ExportArchives.ExportPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(30)));
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(3, cli.Requests.Count);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task A_download_that_breaks_off_saves_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        byte[] body = ExportArchives.Server();
        Assert.True(body.Length > 1000, "The archive is too small to break off after 1,000 bytes.");
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName, breakAfter: 1000);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            ["✗ The download broke off: the connection closed before the response was complete.", "  Run the command again."],
            cli.StderrLines);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task Ctrl_c_during_the_download_saves_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.OnBodyEnd = interrupt.Cancel;
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName, stallAfter: 100);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["✗ The command was cancelled."], cli.StderrLines);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task On_a_terminal_the_progress_line_says_when_the_archive_is_checked()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);

        int exit = await cli.RunAsync("export", "-o", folder);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("\rChecking the archive", cli.Stderr, StringComparison.Ordinal);
        Assert.EndsWith("\r", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", cli.Stderr, StringComparison.Ordinal);
        Assert.StartsWith("✓ Workspace acme exported to", cli.StdoutLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_unix_the_archive_is_readable_by_its_owner_only_also_after_force()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes.");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, ExportArchives.Server(), ZipMediaType, ExportArchives.SuggestedName);
        string fresh = Path.Combine(Folder(cli), "fresh.zip");
        string existing = Existing(cli);
        File.SetUnixFileMode(existing, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        int first = await cli.RunAsync("export", "-o", fresh);
        int second = await cli.RunAsync("export", "-o", existing, "--force");

        Assert.Equal(ExitCodes.Success, first);
        Assert.Equal(ExitCodes.Success, second);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(fresh));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(existing));
    }

    /// <summary>
    /// Runs the export of an archive that fails its check twice: into a new file, then with <c>--force</c> over an
    /// existing one. Fails unless neither run left a file, a temporary file or a line on standard output, and the existing
    /// file kept its bytes.
    /// </summary>
    /// <returns>The exit codes of both runs and the standard error lines of the first.</returns>
    private static async Task<(int Fresh, int Forced, string[] Lines)> FailCheckAsync(byte[] body)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(ExportArchives.ExportPath, body, ZipMediaType, ExportArchives.SuggestedName);
        string folder = Folder(cli);
        string fresh = Path.Combine(folder, "fresh.zip");
        string existing = Path.Combine(folder, "nightly.zip");
        await File.WriteAllBytesAsync(existing, new byte[] { 9 }, TestContext.Current.CancellationToken);

        int first = await cli.RunAsync("export", "-o", fresh);
        string[] lines = cli.StderrLines;
        string stdout = cli.Stdout;
        cli.ClearOutput();
        int second = await cli.RunAsync("export", "-o", existing, "--force");

        Assert.Equal(string.Empty, stdout);
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.False(File.Exists(fresh));
        Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(existing, TestContext.Current.CancellationToken));
        Assert.Equal([existing], Directory.GetFiles(folder));
        return (first, second, lines);
    }

    /// <summary>The success line of a saved archive.</summary>
    private static string Saved(string target, byte[] body) =>
        "✓ Workspace acme exported to " + target + " (" + DisplayFormat.Bytes(body.Length) + ").";

    /// <summary>A row of the <c>Rows in the archive</c> section: the label padded to the longest one, <c>Abuse reports</c>.</summary>
    private static string Row(string label, string rows) => label.PadRight("Abuse reports".Length + 2) + rows;

    /// <summary>A new directory in the scratch directory, for the archives of one test.</summary>
    private static string Folder(CliHarness cli)
    {
        string folder = Path.Combine(cli.ScratchPath, "backups");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>An existing file of one byte, 9, in <see cref="Folder"/>.</summary>
    private static string Existing(CliHarness cli)
    {
        string existing = Path.Combine(Folder(cli), "nightly.zip");
        File.WriteAllBytes(existing, new byte[] { 9 });
        return existing;
    }

    /// <summary>The temporary files a download left in a directory.</summary>
    private static string[] TemporaryFiles(string folder) => Directory.GetFiles(folder, "*.tmp");
}
