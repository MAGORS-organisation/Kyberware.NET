using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary><c>links import</c>: the report, <c>--resume</c> and <c>--dry-run</c>.</summary>
public sealed class LinkImportReportTests
{
    [Fact]
    public async Task The_report_lists_every_row_and_leaves_no_temporary_file()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--report", report);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "{\"row\":1,\"ref\":\"row-1\",\"status\":\"created\",\"id\":\"1001\",\"short_url\":\"https://go.example.com/gen1001\"}",
                "{\"row\":2,\"ref\":\"row-2\",\"status\":\"created\",\"id\":\"1002\",\"short_url\":\"https://go.example.com/gen1002\"}",
            ],
            File.ReadAllLines(report));
        Assert.Empty(Directory.GetFiles(cli.ScratchPath, "*.tmp"));
        Assert.Contains("· Report written to " + report + ".", cli.StdoutLines);
    }

    [Fact]
    public async Task An_existing_report_is_refused_before_the_input_is_read_unless_forced()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string report = cli.WriteFile("report.ndjson", "old\n");

        int refused = await cli.RunAsync("links", "import", Path.Combine(cli.ScratchPath, "missing.ndjson"), "--report", report);

        Assert.Equal(ExitCodes.Usage, refused);
        Assert.Equal("✗ " + report + " already exists. Add --force to replace it.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1), "--report", report, "--force");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.StartsWith("{\"row\":1,", File.ReadAllText(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_report_must_be_another_file_than_the_resumed_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", "links.ndjson", "--resume", report, "--report", report);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --report must name another file than --resume.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_report_that_cannot_be_written_is_a_warning_that_keeps_the_exit_code()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string directory = Path.Combine(cli.ScratchPath, "reports");
        Directory.CreateDirectory(directory);

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1), "--report", directory);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("! Cannot write the report " + directory + ": it is a directory.", cli.StderrLines);
        Assert.DoesNotContain(cli.StdoutLines, line => line.StartsWith("· Report written", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stopped_import_without_report_writes_one_in_the_current_directory_and_names_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));
        int seconds = BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(), 0);
        cli.Now = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
        string name = ImportReport.DefaultPath(cli.Now);
        string written = Path.Combine(Directory.GetCurrentDirectory(), name);

        try
        {
            int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1));

            Assert.Equal(ExitCodes.ServerError, exit);
            Assert.True(File.Exists(written));
            Assert.Contains("· Report written to " + name + ".", cli.StdoutLines);
            Assert.Contains("--resume", cli.Stderr, StringComparison.Ordinal);
            Assert.Contains(name, cli.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(written);
        }
    }

    [Fact]
    public async Task A_taken_default_report_name_gets_a_number_and_the_hint_names_the_file_this_run_wrote()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));
        int seconds = BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(), 0);
        cli.Now = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
        string taken = ImportReport.DefaultPath(cli.Now);
        string numbered = ImportReport.DefaultPath(cli.Now, 2);
        string takenFile = Path.Combine(Directory.GetCurrentDirectory(), taken);
        string numberedFile = Path.Combine(Directory.GetCurrentDirectory(), numbered);
        File.WriteAllText(takenFile, "the report of another import\n");

        try
        {
            int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1));

            Assert.Equal(ExitCodes.ServerError, exit);
            Assert.Equal("the report of another import\n", File.ReadAllText(takenFile));
            Assert.Equal("unknown", (string?)JsonNode.Parse(Assert.Single(File.ReadAllLines(numberedFile)))!["status"]);
            Assert.Contains("· Report written to " + numbered + ".", cli.StdoutLines);
            Assert.DoesNotContain(cli.StderrLines, line => line.StartsWith("! Cannot write the report", StringComparison.Ordinal));
            string stderr = Flat(cli);
            Assert.Contains(numbered + " lists every row.", stderr, StringComparison.Ordinal);
            Assert.Contains("--resume " + numbered + "`.", stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("--resume " + taken, stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(takenFile);
            File.Delete(numberedFile);
        }
    }

    [Fact]
    public void Numbered_default_report_names_keep_the_utc_time()
    {
        DateTimeOffset now = new(2026, 12, 1, 13, 4, 5, TimeSpan.FromHours(1));

        Assert.Equal("kyberware-import-20261201-120405.ndjson", ImportReport.DefaultPath(now, 1));
        Assert.Equal("kyberware-import-20261201-120405-2.ndjson", ImportReport.DefaultPath(now, 2));
        Assert.Equal("kyberware-import-20261201-120405-17.ndjson", ImportReport.DefaultPath(now, 17));
    }

    [Fact]
    public async Task A_stopped_import_whose_report_cannot_be_written_names_no_report_in_the_hint()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));
        string directory = Path.Combine(cli.ScratchPath, "reports");
        Directory.CreateDirectory(directory);

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1), "--report", directory);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("! Cannot write the report " + directory + ": it is a directory.", cli.StderrLines);
        string stderr = Flat(cli);
        Assert.Contains(
            "0 rows were not sent and 1 has an unknown result; no report could be written, so check which links were created before you import the file again.",
            stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_resume_hint_repeats_the_options_that_shape_the_rows()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));
        string file = cli.WriteFile("links.txt", "{\"target_url\":\"https://a.example/1\"}\n");
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync(
            "links", "import", file,
            "--format", "NDJSON",
            "--domain", LinkFixtures.LinkHost,
            "--template", "Autumn",
            "--tag", "spring, black friday",
            "--tag", "q4",
            "--batch-size", "7",
            "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "Continue with `kyberware links import " + LinkImportCommand.Quote(file)
                + " --format ndjson --domain go.example.com --template Autumn --tag spring --tag \"black friday\" --tag q4"
                + " --batch-size 7 --resume " + LinkImportCommand.Quote(report) + "`.",
            Flat(cli),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_such_options_the_resume_hint_is_the_plain_command()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([], breakAfter: true));
        string file = WriteRows(cli, 1);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains(
            "Continue with `kyberware links import " + LinkImportCommand.Quote(file) + " --resume " + LinkImportCommand.Quote(report) + "`.",
            Flat(cli),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_report_is_named_after_the_utc_time()
    {
        Assert.Equal(
            "kyberware-import-20261201-120405.ndjson",
            ImportReport.DefaultPath(new DateTimeOffset(2026, 12, 1, 13, 4, 5, TimeSpan.FromHours(1))));
    }

    [Fact]
    public async Task Resume_skips_the_rows_the_earlier_run_created_and_sends_the_others_again()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string earlier = cli.WriteFile(
            "earlier.ndjson",
            "{\"row\":1,\"ref\":\"row-1\",\"status\":\"created\",\"id\":\"900\",\"short_url\":\"https://go.example.com/x\"}\n"
                + "{\"row\":2,\"ref\":\"row-2\",\"status\":\"failed\",\"error\":\"https://kyberware.net/problems/slug-taken\"}\n"
                + "{\"row\":3,\"ref\":\"row-3\",\"status\":\"not_sent\"}\n");

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 3), "--resume", earlier, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["row-2", "row-3"], ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        JsonObject skipped = Results(cli)[0];
        Assert.Equal("skipped", (string?)skipped["status"]);
        Assert.Equal("900", (string?)skipped["id"]);
        Assert.Equal("https://go.example.com/x", (string?)skipped["short_url"]);
    }

    [Fact]
    public async Task A_resumed_table_names_the_skipped_rows()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string earlier = cli.WriteFile("earlier.ndjson", "{\"row\":1,\"ref\":\"row-1\",\"status\":\"skipped\",\"id\":\"900\"}\n");

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 2), "--resume", earlier);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("✓ 1 link created.", cli.StdoutLines);
        Assert.Contains("· 1 row was created by the earlier import and skipped.", cli.StdoutLines);
    }

    [Fact]
    public async Task Rows_with_an_unknown_result_are_sent_again_only_with_retry_unknown()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string earlier = cli.WriteFile(
            "earlier.ndjson",
            "{\"row\":1,\"ref\":\"row-1\",\"status\":\"created\",\"id\":\"900\"}\n{\"row\":2,\"ref\":\"row-2\",\"status\":\"unknown\"}\n");
        string file = WriteRows(cli, 2);

        int refused = await cli.RunAsync("links", "import", file, "--resume", earlier);

        Assert.Equal(ExitCodes.Usage, refused);
        Assert.StartsWith("✗ 1 row has an unknown result in " + earlier + ": row-2.", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Contains("Check it with `kyberware links get`, then add --retry-unknown to send it again.", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));

        int exit = await cli.RunAsync("links", "import", file, "--resume", earlier, "--retry-unknown");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["row-2"], ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
    }

    [Fact]
    public async Task A_file_that_is_no_report_cannot_be_resumed()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string earlier = cli.WriteFile("earlier.ndjson", "{\"target_url\":\"https://a.example/1\"}\n");

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 1), "--resume", earlier);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + earlier + " is not an import report.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_report_on_standard_input_is_resumed()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.StdinBytes = Encoding.UTF8.GetBytes(
            "{\"row\":1,\"ref\":\"row-1\",\"status\":\"created\",\"id\":\"900\",\"short_url\":\"https://go.example.com/x\"}\n");

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 2), "--resume", "-", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["row-2"], ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        Assert.Equal("skipped", (string?)Results(cli)[0]["status"]);
    }

    [Fact]
    public async Task Standard_input_cannot_hold_both_the_rows_and_the_report()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.StdinBytes = Encoding.UTF8.GetBytes("{\"target_url\":\"https://a.example/1\"}\n");

        int exit = await cli.RunAsync("links", "import", "-", "--format", "ndjson", "--resume", "-");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Standard input can hold either the rows or the report of --resume, not both.", cli.StderrLines[0]);
        Assert.Equal("  Name the report with --resume <file>.", cli.StderrLines[1]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_dry_run_checks_every_row_like_the_server_and_sends_nothing()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());
        string tags = string.Join(",", Enumerable.Range(1, 32).Select(i => "\"t" + i.ToString(CultureInfo.InvariantCulture) + "\""));
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"slug\":\"spring-sale\"}\n"
                + "{\"target_url\":\"https://a.example/2\",\"tags\":[" + tags + "]}\n"
                + "{\"target_url\":\"https://a.example/3\",\"slug\":\"abcdefgh\"}\n"
                + "{\"target_url\":\"https://a.example/4\",\"slug\":\"static\"}\n"
                + "{\"target_url\":\"https://a.example/5\",\"starts_at\":\"2026-12-24T00:00:00Z\",\"expires_at\":\"2026-12-01T00:00:00Z\"}\n"
                + "{\"target_url\":\"https://a.example/6\",\"routing_rules\":[{\"id\":\"ios\",\"when\":{\"platform\":[\"ios\"]},\"then\":{\"action\":\"web\",\"url\":\"https://a.example/i\"}}]}\n"
                + "{\"target_url\":\"https://a.example/7\",\"domain_id\":\"not-a-guid\"}\n"
                + "{\"target_url\":\"https://a.example/8\",\"slug\":\"Bad Slug!\"}\n");

        int exit = await cli.RunAsync("links", "import", file, "--template", "Autumn", "--dry-run", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        List<JsonObject> results = Results(cli);
        Assert.Equal(["valid", "invalid", "invalid", "invalid", "invalid", "invalid", "invalid", "invalid"], results.Select(result => (string)result["status"]!));
        Assert.Equal("A link may carry at most 32 tags; this row has 33 with its template.", (string?)results[1]["detail"]);
        Assert.Equal(
            "A custom slug must be 3 to 7 characters, or at least 9, so that it cannot be confused with a generated one.",
            (string?)results[2]["detail"]);
        Assert.Equal("That slug is reserved by the engine and cannot be used for a link.", (string?)results[3]["detail"]);
        Assert.Equal("The expiry must be later than the activation instant.", (string?)results[4]["detail"]);
        Assert.StartsWith("The routing rules are not valid: ", (string?)results[5]["detail"], StringComparison.Ordinal);
        Assert.StartsWith("The row is not a valid link: ", (string?)results[6]["detail"], StringComparison.Ordinal);
        Assert.Equal("The slug contains characters that are not allowed. Use letters, digits and hyphens.", (string?)results[7]["detail"]);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, ToolTestSupport.TemplatePath));
    }

    [Fact]
    public async Task A_dry_run_of_good_rows_says_so_and_writes_the_report_when_asked()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string report = Path.Combine(cli.ScratchPath, "dry.ndjson");

        int exit = await cli.RunAsync("links", "import", WriteRows(cli, 2), "--dry-run", "--report", report);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Contains("✓ All 2 rows are valid.", cli.StdoutLines);
        Assert.All(File.ReadAllLines(report), line => Assert.Contains("\"status\":\"valid\"", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_dry_run_with_bad_rows_names_how_many()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.ndjson", "{\"target_url\":\"https://a.example/1\"}\n{\"slug\":\"x\"}\n{\"slug\":\"y\"}\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains("! 2 of 3 rows are not valid.", cli.StderrLines);
    }

    [Fact]
    public async Task Null_members_count_as_missing_in_a_dry_run()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"tags\":null}\n"
                + "{\"target_url\":\"https://a.example/2\",\"routing_rules\":null,\"utm\":null,\"title\":null}\n"
                + "{\"ref\":\"r3\",\"link\":{\"target_url\":null}}\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run", "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal(["valid", "valid", "invalid"], results.Select(result => (string)result["status"]!));
        Assert.Equal("The row has no target_url.", (string?)results[2]["detail"]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Null_members_are_left_out_of_the_rows_sent()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"tags\":null,\"routing_rules\":null}\n"
                + "{\"ref\":\"b\",\"link\":{\"target_url\":\"https://a.example/2\",\"tags\":null}}\n");

        int exit = await cli.RunAsync("links", "import", file, "--tag", "q4");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "{\"ref\":\"row-1\",\"link\":{\"target_url\":\"https://a.example/1\",\"domain_id\":\"" + LinkFixtures.DomainId + "\",\"tags\":[\"q4\"]}}\n"
                + "{\"ref\":\"b\",\"link\":{\"target_url\":\"https://a.example/2\",\"domain_id\":\"" + LinkFixtures.DomainId + "\",\"tags\":[\"q4\"]}}\n",
            Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)).Body);
    }

    [Fact]
    public async Task A_dash_report_is_refused_before_the_input_is_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "import", Path.Combine(cli.ScratchPath, "missing.ndjson"), "--report", "-");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ --report needs a file name; the import result already goes to standard output.",
                "  Add --output json for a machine-readable result.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.False(File.Exists(Path.Combine(Environment.CurrentDirectory, "-")));
    }

    [Theory]
    [InlineData("--report", " ", "✗ Name the report file with --report <path>.")]
    [InlineData("--report", "", "✗ Name the report file with --report <path>.")]
    [InlineData("--resume", " ", "✗ Name the report file with --resume <path>, or - for standard input.")]
    [InlineData("--resume", "", "✗ Name the report file with --resume <path>, or - for standard input.")]
    public async Task A_blank_report_name_is_refused_before_the_input_is_read(string option, string value, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "import", Path.Combine(cli.ScratchPath, "missing.ndjson"), option, value);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal([message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_blank_report_and_resume_name_the_report_first()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "import", Path.Combine(cli.ScratchPath, "missing.ndjson"), "--resume", " ", "--report", " ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Name the report file with --report <path>."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task An_empty_or_blank_input_file_name_is_refused_before_any_request(string path)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "import", path);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Name the file to import, or - for standard input."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    private static async Task SetUpAsync(CliHarness cli)
    {
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
    }

    private static string WriteRows(CliHarness cli, int count)
    {
        StringBuilder text = new();
        for (int i = 1; i <= count; i++)
        {
            text.Append("{\"target_url\":\"https://a.example/").Append(i.ToString(CultureInfo.InvariantCulture)).Append("\"}\n");
        }

        return cli.WriteFile("links.ndjson", text.ToString());
    }

    /// <summary>Standard error as one line: a long hint wraps at the console width, so its lines are joined again.</summary>
    private static string Flat(CliHarness cli) => string.Join(" ", cli.StderrLines.Select(line => line.Trim()));

    private static List<JsonObject> Results(CliHarness cli) =>
        Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Select(item => Assert.IsType<JsonObject>(item)).ToList();
}
