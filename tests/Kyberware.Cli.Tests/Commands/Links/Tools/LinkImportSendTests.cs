using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary><c>links import</c>: batches, the answers of the bulk endpoint and how an import stops.</summary>
public sealed class LinkImportSendTests
{
    private const string CapDetail = "The batch exceeds the maximum of 1 rows. Everything up to that row was created; split the remainder into another batch.";

    [Fact]
    public async Task Rows_go_in_batches_of_the_batch_size_each_with_a_key_of_its_own_and_progress_on_stderr()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
        string file = WriteRows(cli, 3);

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "2", "--output", "json");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> batches = cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath);
        Assert.Equal(2, batches.Count);
        Assert.Equal(["row-1", "row-2"], ToolTestSupport.Refs(batches[0]));
        Assert.Equal(["row-3"], ToolTestSupport.Refs(batches[1]));
        Assert.NotEqual(batches[0].Headers["Idempotency-Key"], batches[1].Headers["Idempotency-Key"]);
        Assert.Equal(["· Batch 1 of 2: 2 rows, 2 created, 0 failed.", "· Batch 2 of 2: 1 row, 1 created, 0 failed."], cli.StderrLines);
        List<JsonObject> results = Results(cli);
        Assert.Equal(["created", "created", "created"], results.Select(result => (string)result["status"]!));
        Assert.Equal("1001", (string?)results[0]["id"]);
        Assert.Equal("https://go.example.com/gen1001", (string?)results[0]["short_url"]);
    }

    /// <summary>
    /// For example <c>&gt; result.txt</c> on a full disk. Without the other batches and the report, a second import would make the
    /// first links again.
    /// </summary>
    [Fact]
    public async Task A_progress_line_that_cannot_be_written_goes_to_standard_error_and_the_import_continues()
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace };
        await SetUpAsync(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
        string file = WriteRows(cli, 3);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "1", "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath).Count);
        Assert.Equal(["created", "created", "created"], ReportLines(report).Select(line => (string)line["status"]!));
        Assert.Equal(
            [
                "! Batch 1 of 3: 1 row, 1 created, 0 failed.",
                "! Batch 2 of 3: 1 row, 1 created, 0 failed.",
                "! Batch 3 of 3: 1 row, 1 created, 0 failed.",
                "✗ Cannot write the result to standard output: No space left on device.",
                "  Check that the program or file that receives the result is still there.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_stopped_import_names_its_report_also_when_the_result_cannot_be_written()
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace };
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([ToolTestSupport.Created("row-1", "1001", "a")]));
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "1", "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ The import stopped after row 1: The server's answers did not line up with the rows sent.", cli.StderrLines);
        Assert.Contains(report + " lists every row.", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_batch_holds_at_most_eight_mebibytes()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
        string title = new('x', 255_000);
        StringBuilder text = new();
        for (int i = 1; i <= 33; i++)
        {
            text.Append("{\"title\":\"").Append(title).Append("\",\"target_url\":\"https://a.example/")
                .Append(i.ToString(CultureInfo.InvariantCulture)).Append("\"}\n");
        }

        string file = cli.WriteFile("big.ndjson", text.ToString());

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> batches = cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath);
        Assert.Equal(2, batches.Count);
        Assert.Equal(32, ToolTestSupport.Refs(batches[0]).Count);
        Assert.Equal(["row-33"], ToolTestSupport.Refs(batches[1]));
        Assert.True(Encoding.UTF8.GetByteCount(batches[0].Body!) <= BulkImporter.MaxBatchBytes);
    }

    [Fact]
    public async Task Refused_rows_are_listed_and_exit_with_five()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse(
        [
            ToolTestSupport.Created("row-1", "1001", "gen1001"),
            ToolTestSupport.Failed("row-2", "slug-taken", "The slug is taken on that domain."),
            ToolTestSupport.Failed(null, "validation-failed", "The JSON value could not be read."),
        ]));
        string file = WriteRows(cli, 3);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains(cli.StdoutLines, line => line.Contains("row-2", StringComparison.Ordinal)
            && line.Contains("failed", StringComparison.Ordinal)
            && line.EndsWith("The slug is taken on that domain.", StringComparison.Ordinal));
        Assert.Contains(cli.StdoutLines, line => line.Contains("row-3", StringComparison.Ordinal)
            && line.EndsWith("The JSON value could not be read.", StringComparison.Ordinal));
        Assert.Contains("✓ 1 link created.", cli.StdoutLines);
        Assert.Contains("! 2 rows failed.", cli.StderrLines);
    }

    [Fact]
    public async Task A_result_for_another_row_stops_the_import_with_the_rows_unknown()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => CliHarness.NdjsonResponse([ToolTestSupport.Created("zzz", "1001", "a")]));
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "1", "--report", report);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ The import stopped before row 1: The server's answers did not line up with the rows sent.", cli.StderrLines);
        Assert.Contains("1 row was not sent and 1 has an unknown result;", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("--resume", cli.Stderr, StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        List<JsonObject> lines = ReportLines(report);
        Assert.Equal(["unknown", "not_sent"], lines.Select(line => (string)line["status"]!));
        Assert.Contains("! 1 row has an unknown result: it may have been created. Check it before you import it again.", cli.StderrLines);
        Assert.Contains("· 1 row was not sent.", cli.StdoutLines);
        Assert.Contains("· Report written to " + report + ".", cli.StdoutLines);
    }

    [Fact]
    public async Task An_answer_that_breaks_off_leaves_the_rest_of_the_batch_unknown_and_later_batches_not_sent()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            ToolTestSupport.BulkPath,
            _ => CliHarness.NdjsonResponse([ToolTestSupport.Created("row-1", "1001", "gen1001")], breakAfter: true));
        string file = WriteRows(cli, 3);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "2", "--report", report, "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["created", "unknown", "not_sent"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Contains("✗ The import stopped after row 1: The server's answer broke off before every row had a result.", cli.StderrLines);
        Assert.Contains("· Report written to " + report + ".", cli.StderrLines);
        Assert.Equal(["created", "unknown", "not_sent"], ReportLines(report).Select(line => (string)line["status"]!));
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Get && request.Uri.AbsolutePath == ToolTestSupport.LinksPath);
    }

    [Fact]
    public async Task Unknown_rows_with_their_own_slug_are_looked_up_after_a_stop()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            HttpResponseMessage response = CliHarness.NdjsonResponse([ToolTestSupport.Created("row-1", "1001", "spring")], breakAfter: true);
            response.Headers.Date = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            return response;
        });
        cli.AnswerWith(HttpMethod.Get, ToolTestSupport.LinksPath, request =>
        {
            string query = request.RequestUri!.Query;
            JsonObject link = query.Contains("search=winter", StringComparison.Ordinal)
                ? LinkFixtures.LinkObject("winter", "2002")
                : LinkFixtures.LinkObject("summer", "2003");
            link["created_at"] = query.Contains("search=winter", StringComparison.Ordinal)
                ? "2026-12-01T11:59:30+00:00"
                : "2026-11-20T10:00:00+00:00";
            return CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(link));
        });
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"slug\":\"spring\"}\n"
                + "{\"target_url\":\"https://a.example/2\",\"slug\":\"Winter\"}\n"
                + "{\"target_url\":\"https://a.example/3\",\"slug\":\"summer\"}\n"
                + "{\"target_url\":\"https://a.example/4\"}\n");

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"), "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal(["created", "created", "unknown", "unknown"], results.Select(result => (string)result["status"]!));
        Assert.Equal("2002", (string?)results[1]["id"]);
        Assert.Equal("https://go.example.com/winter", (string?)results[1]["short_url"]);
        Assert.Equal(UnknownRowSettler.FoundDetail, (string?)results[1]["detail"]);
        List<CapturedRequest> lookups = cli.RequestsTo(HttpMethod.Get, ToolTestSupport.LinksPath);
        Assert.Equal(2, lookups.Count);
        Assert.Equal("search=winter&domain_id=" + LinkFixtures.DomainId + "&limit=200", lookups[0].Uri.Query.TrimStart('?'));
        Assert.Contains("✗ The import stopped after row 1: The server's answer broke off before every row had a result.", cli.StderrLines);
        Assert.Contains("0 rows were not sent and 2 have an unknown result;", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_summary_of_an_earlier_batch_with_the_same_key_stops_the_import()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.Answer(HttpMethod.Post, ToolTestSupport.BulkPath, HttpStatusCode.OK, "{\"created\":2,\"failed\":0}");
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"), "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        List<JsonObject> results = Results(cli);
        Assert.All(results, result => Assert.Equal("unknown", (string?)result["status"]));
        Assert.All(
            results,
            result => Assert.Equal(
                "The server returned the summary of an earlier import with the same key (created 2, failed 0).",
                (string?)result["detail"]));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(20, 20)]
    [InlineData(120, 60)]
    public async Task A_busy_server_is_tried_again_with_the_same_key_and_body(int? retryAfter, int wait)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Post,
            ToolTestSupport.BulkPath,
            () => CliHarness.ProblemResponse(
                HttpStatusCode.TooManyRequests,
                "rate-limited",
                retryAfter: retryAfter is int seconds ? TimeSpan.FromSeconds(seconds) : null),
            () => CliHarness.NdjsonResponse(
            [
                ToolTestSupport.Created("row-1", "1001", "a"),
                ToolTestSupport.Created("row-2", "1002", "b"),
            ]));
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> attempts = cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath);
        Assert.Equal(2, attempts.Count);
        Assert.Equal(attempts[0].Headers["Idempotency-Key"], attempts[1].Headers["Idempotency-Key"]);
        Assert.Equal(attempts[0].Body, attempts[1].Body);
        Assert.Equal([TimeSpan.FromSeconds(wait)], cli.Delays);
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"· The server is busy with other imports. Trying batch 1 again in {wait} seconds."),
            cli.StdoutLines);
    }

    [Fact]
    public async Task An_attempt_with_the_same_key_still_running_is_waited_for()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Post,
            ToolTestSupport.BulkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "idempotency-conflict", "The first batch with this idempotency key has not finished."),
            () => CliHarness.NdjsonResponse([ToolTestSupport.Created("row-1", "1001", "a")]));
        string file = WriteRows(cli, 1);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([TimeSpan.FromSeconds(5)], cli.Delays);
        List<CapturedRequest> attempts = cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath);
        Assert.Equal(attempts[0].Headers["Idempotency-Key"], attempts[1].Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task A_server_that_stays_busy_stops_the_import_with_every_row_not_sent()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerSequence(HttpMethod.Post, ToolTestSupport.BulkPath, () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited"));
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"), "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(BulkImporter.MaxAttempts, cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath).Count);
        Assert.Equal(["not_sent", "not_sent"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Contains(cli.StderrLines, line => line.StartsWith("✗ The import stopped before row 1: ", StringComparison.Ordinal));
        Assert.Contains("2 rows were not sent and 0 have an unknown result;", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_redirect_stops_the_import_with_the_batch_not_sent_so_resume_sends_it_again()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.PermanentRedirect);
            response.Headers.Location = new Uri("https://api.example.com/api/v1/links/bulk");
            return response;
        });
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "r.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--domain", LinkFixtures.DomainId, "--report", report, "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Equal(["not_sent", "not_sent"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Equal(["not_sent", "not_sent"], ReportLines(report).Select(line => (string)line["status"]!));
        Assert.All(ReportLines(report), line => Assert.Equal(BulkImporter.NotSentDetail, (string?)line["detail"]));
        Assert.Contains(
            cli.StderrLines,
            line => line.StartsWith("✗ The import stopped before row 1: The Kyberware server at ", StringComparison.Ordinal)
                && line.Contains("redirected the request to https://api.example.com.", StringComparison.Ordinal));
        Assert.Contains("2 rows were not sent and 0 have an unknown result;", cli.Stderr, StringComparison.Ordinal);

        ToolTestSupport.AnswerBulkCreated(cli);
        int resumed = await cli.RunAsync(
            "links", "import", file, "--domain", LinkFixtures.DomainId, "--resume", report, "--report", Path.Combine(cli.ScratchPath, "r2.ndjson"));

        Assert.Equal(ExitCodes.Success, resumed);
        Assert.Equal(["row-1", "row-2"], ToolTestSupport.Refs(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)[^1]));
    }

    [Fact]
    public async Task A_refused_key_stops_the_import_with_its_exit_code()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            ToolTestSupport.BulkPath,
            _ => CliHarness.JsonResponse(
                HttpStatusCode.Forbidden,
                """{"type":"https://tools.ietf.org/html/rfc9110","title":"Forbidden","status":403}""",
                "application/problem+json"));
        string file = WriteRows(cli, 1);

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"));

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Contains(cli.StderrLines, line => line.StartsWith("✗ The import stopped before row 1: This key is not allowed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rows_past_the_servers_row_cap_go_into_the_next_batches_with_new_keys()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        int calls = 0;
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            List<string> refs = ToolTestSupport.Refs(cli.Requests[^1]);
            if (calls++ == 0)
            {
                return CliHarness.NdjsonResponse(
                [
                    ToolTestSupport.Created(refs[0], "1001", "a"),
                    ToolTestSupport.Failed(null, "payload-too-large", CapDetail),
                ]);
            }

            return CliHarness.NdjsonResponse(refs.Select(reference => ToolTestSupport.Created(reference, "2" + reference[^1..], "b" + reference[^1..])));
        });
        string file = WriteRows(cli, 3);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> batches = cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath);
        Assert.Equal(3, batches.Count);
        Assert.Equal(["row-1", "row-2", "row-3"], ToolTestSupport.Refs(batches[0]));
        Assert.Equal(["row-2"], ToolTestSupport.Refs(batches[1]));
        Assert.Equal(["row-3"], ToolTestSupport.Refs(batches[2]));
        Assert.Equal(3, batches.Select(batch => batch.Headers["Idempotency-Key"]).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            [
                "· Batch 1 of 1: 1 row, 1 created, 0 failed.",
                "· Batch 2 of 3: 1 row, 1 created, 0 failed.",
                "· Batch 3 of 3: 1 row, 1 created, 0 failed.",
                "✓ 3 links created.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_row_cap_on_the_first_line_stops_the_import()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(
            HttpMethod.Post,
            ToolTestSupport.BulkPath,
            _ => CliHarness.NdjsonResponse([ToolTestSupport.Failed(null, "payload-too-large", CapDetail)]));
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"), "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["not_sent", "not_sent"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Contains(
            cli.StderrLines,
            line => line.StartsWith("✗ The import stopped before row 1: The server accepts no rows in a batch: The batch exceeds", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_batch_that_a_too_old_server_refused_was_not_sent()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            cli.ServerNamesItsApi = false;
            return CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed");
        });
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file, "--report", Path.Combine(cli.ScratchPath, "r.ndjson"), "--json");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["not_sent", "not_sent"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Contains("✗ The import stopped before row 1: This server is too old for this CLI client.", cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Ctrl_c_while_a_batch_streams_leaves_its_rows_unknown_writes_the_report_and_exits_with_130()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            interrupt.Cancel();
            return CliHarness.NdjsonResponse([ToolTestSupport.Created("row-1", "1001", "a")]);
        });
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "1", "--report", report);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(["unknown", "not_sent"], ReportLines(report).Select(line => (string)line["status"]!));
        Assert.Contains("✗ The import stopped before row 1: The command was cancelled.", cli.StderrLines);
        Assert.Contains("--resume", cli.Stderr, StringComparison.Ordinal);
    }

    private static IOException NoSpace() => new("No space left on device");

    private static async Task SetUpAsync(CliHarness cli)
    {
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
    }

    [Fact]
    public async Task The_answer_is_read_to_its_end_so_the_server_can_finish_the_batch()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        List<BreakingStream> answers = [];
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ => Tracked(answers, CreatedLines(cli)));
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(Assert.Single(answers).EndReached);
        Assert.Contains("✓ 2 links created.", cli.StdoutLines);
    }

    [Fact]
    public async Task After_a_row_cap_the_answer_is_read_to_its_end_too()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        List<BreakingStream> answers = [];
        int calls = 0;
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            List<string> refs = ToolTestSupport.Refs(cli.Requests[^1]);
            return calls++ == 0
                ? Tracked(answers, [ToolTestSupport.Created(refs[0], "1001", "a"), ToolTestSupport.Failed(null, "payload-too-large", CapDetail)])
                : Tracked(answers, [ToolTestSupport.Created(refs[0], "1002", "b")]);
        });
        string file = WriteRows(cli, 2);

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, answers.Count);
        Assert.All(answers, answer => Assert.True(answer.EndReached));
    }

    [Fact]
    public async Task A_break_or_a_stray_line_after_the_last_result_changes_no_row()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        int calls = 0;
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            List<string> lines = CreatedLines(cli);
            if (calls++ == 0)
            {
                return CliHarness.NdjsonResponse(lines, breakAfter: true);
            }

            lines.Add("{\"unexpected\":true}");
            return CliHarness.NdjsonResponse(lines);
        });
        string file = WriteRows(cli, 4);

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "2", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["created", "created", "created", "created"], Results(cli).Select(result => (string)result["status"]!));
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath).Count);
    }

    [Fact]
    public async Task Ctrl_c_after_the_last_result_keeps_the_results_and_sends_no_more_batches()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, ToolTestSupport.BulkPath, _ =>
        {
            BreakingStream stream = new(Encoding.UTF8.GetBytes(string.Concat(CreatedLines(cli).Select(line => line + "\n"))), breakAtEnd: false)
            {
                OnEnd = interrupt.Cancel,
            };
            return Ndjson(stream);
        });
        string file = WriteRows(cli, 2);
        string report = Path.Combine(cli.ScratchPath, "report.ndjson");

        int exit = await cli.RunAsync("links", "import", file, "--batch-size", "1", "--report", report);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Equal(["created", "not_sent"], ReportLines(report).Select(line => (string)line["status"]!));
        Assert.Contains("✗ The import stopped after row 1: The command was cancelled.", cli.StderrLines);
    }

    /// <summary>A success line for every row of the last bulk request, ids counting up from 1001.</summary>
    private static List<string> CreatedLines(CliHarness cli)
    {
        List<string> lines = [];
        int id = 1001 + (cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath).Count - 1) * 100;
        foreach (string reference in ToolTestSupport.Refs(cli.Requests[^1]))
        {
            string text = (id++).ToString(CultureInfo.InvariantCulture);
            lines.Add(ToolTestSupport.Created(reference, text, "gen" + text));
        }

        return lines;
    }

    /// <summary>An NDJSON answer over a stream the test keeps, to see whether it was read to its end.</summary>
    private static HttpResponseMessage Tracked(List<BreakingStream> answers, IEnumerable<string> lines)
    {
        BreakingStream stream = new(Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line + "\n"))), breakAtEnd: false);
        answers.Add(stream);
        return Ndjson(stream);
    }

    /// <summary>A 200 NDJSON answer over a stream.</summary>
    private static HttpResponseMessage Ndjson(Stream stream)
    {
        StreamContent content = new(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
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

    private static List<JsonObject> Results(CliHarness cli) =>
        Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Select(item => Assert.IsType<JsonObject>(item)).ToList();

    private static List<JsonObject> ReportLines(string path) =>
        File.ReadAllLines(path).Select(line => Assert.IsType<JsonObject>(JsonNode.Parse(line))).ToList();
}
