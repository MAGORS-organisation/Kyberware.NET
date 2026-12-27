using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary><c>links import</c>: reading NDJSON and CSV rows and completing them before they are sent.</summary>
public sealed class LinkImportReadTests
{
    private const string OtherTemplateId = "0193a7c2-0000-7000-8000-00000000c002";

    [Fact]
    public async Task Wrapped_and_bare_ndjson_rows_are_sent_as_bulk_items_with_the_default_domain()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"slug\":\"autumn-a\"}\n"
                + "\n"
                + "{\"ref\":\"b\",\"link\":{\"target_url\":\"https://a.example/2\",\"title\":\"Šaty\"}}\r\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest bulk = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Equal(
            "{\"ref\":\"row-1\",\"link\":{\"target_url\":\"https://a.example/1\",\"slug\":\"autumn-a\",\"domain_id\":\"" + LinkFixtures.DomainId + "\"}}\n"
                + "{\"ref\":\"b\",\"link\":{\"target_url\":\"https://a.example/2\",\"title\":\"Šaty\",\"domain_id\":\"" + LinkFixtures.DomainId + "\"}}\n",
            bulk.Body);
        Assert.Equal("application/x-ndjson", bulk.ContentType);
        Assert.Equal("application/x-ndjson, application/json", bulk.Headers["Accept"]);
        Assert.True(Guid.TryParse(bulk.Headers["Idempotency-Key"], out _));
        Assert.Equal(["· Batch 1 of 1: 2 rows, 2 created, 0 failed.", "✓ 2 links created."], cli.StdoutLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_json_array_is_refused()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.ndjson", "  \n [{\"target_url\":\"https://a.example/1\"}]\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ The file holds a JSON array; write one JSON object per line (NDJSON).", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Rows_that_cannot_be_used_are_invalid_and_not_sent()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.jsonl",
            "{\"target_url\":\"https://a.example/1\",\"titel\":\"x\"}\n"
                + "{\"ref\":\"r2\",\"link\":{\"target_url\":\"https://a.example/2\"},\"extra\":1}\n"
                + "not json\n"
                + "[1]\n"
                + "{\"ref\":5,\"link\":{\"target_url\":\"https://a.example/3\"}}\n"
                + "{\"link\":\"x\"}\n"
                + "{\"slug\":\"no-target\"}\n"
                + "{\"target_url\":\"https://a.example/4\",\"title\":\"a\",\"title\":\"b\"}\n"
                + "{\"target_url\":\"https://a.example/ok\"}\n");

        int exit = await cli.RunAsync("links", "import", file, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal(
            [
                "Unknown field \"titel\". Field names are snake_case, for example target_url.",
                "Unknown field \"extra\". Field names are snake_case, for example target_url.",
                "The row is not a JSON object.",
                "The row is not a JSON object.",
                "The field \"ref\" must be a string.",
                "The field \"link\" must be a JSON object.",
                "The row has no target_url.",
                "The field \"title\" appears twice.",
            ],
            results.Take(8).Select(result => (string)result["detail"]!));
        Assert.All(results.Take(8), result => Assert.Equal("invalid", (string?)result["status"]));
        Assert.All(results.Take(8), result => Assert.Equal("local", (string?)result["error"]));
        Assert.Equal("created", (string?)results[8]["status"]);
        Assert.Equal(9, (int?)results[8]["row"]);
        Assert.Equal(["row-9"], ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
    }

    [Theory]
    [InlineData(false, "created")]
    [InlineData(true, "valid")]
    public async Task A_row_with_half_of_a_character_is_invalid_and_the_other_rows_go_on(bool dryRun, string status)
    {
        // JavaScript writes such a row when it cuts a text in the middle of an emoji.
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"target_url\":\"https://a.example/1\",\"title\":\"Sale \\ud83d\\ude00\"}\n"
                + "{\"target_url\":\"https://a.example/2\",\"title\":\"Sale \\ud83d\"}\n"
                + "{\"target_url\":\"https://a.example/\\ude00\"}\n"
                + "{\"ref\":\"\\ud83d\",\"link\":{\"target_url\":\"https://a.example/4\"}}\n"
                + "{\"target_url\":\"https://a.example/5\",\"utm\":{\"\\ud83d\":\"x\"}}\n"
                + "{\"\\ud83d\":\"x\"}\n"
                + "{\"target_url\":\"https://a.example/7\"}\n");

        int exit = await cli.RunAsync(["links", "import", file, "--json", .. dryRun ? ["--dry-run"] : Array.Empty<string>()]);

        Assert.True(exit == ExitCodes.InvalidData, cli.Stderr);
        List<JsonObject> results = Results(cli);
        Assert.Equal([status, "invalid", "invalid", "invalid", "invalid", "invalid", status], results.Select(result => (string)result["status"]!));
        Assert.All(
            results.Take(1..6),
            result => Assert.Equal("A text in the row has only half of a character, for example of an emoji.", (string?)result["detail"]));
    }

    [Fact]
    public async Task Rows_are_completed_with_domain_template_tags_and_an_empty_target_where_the_api_takes_one()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"ref\":\"t\",\"link\":{\"title\":\"From template\"}}\n"
                + "{\"target_url\":\"https://a.example/x\",\"tags\":[\"own\"],\"campaign_id\":\"" + OtherTemplateId + "\",\"domain_id\":\""
                + LinkFixtures.OtherDomainId + "\"}\n");

        int exit = await cli.RunAsync(
            "links", "import", file, "--domain", LinkFixtures.LinkHost, "--template", "autumn", "--tag", "q4,promo", "--tag", "extra");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest bulk = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Equal(
            "{\"ref\":\"t\",\"link\":{\"title\":\"From template\",\"domain_id\":\"" + LinkFixtures.DomainId + "\",\"campaign_id\":\""
                + LinkFixtures.TemplateId + "\",\"tags\":[\"q4\",\"promo\",\"extra\"],\"target_url\":\"\"}}\n"
                + "{\"ref\":\"row-2\",\"link\":{\"target_url\":\"https://a.example/x\",\"tags\":[\"own\",\"q4\",\"promo\",\"extra\"],\"campaign_id\":\""
                + OtherTemplateId + "\",\"domain_id\":\"" + LinkFixtures.OtherDomainId + "\"}}\n",
            bulk.Body);
    }

    [Fact]
    public async Task A_row_with_rules_needs_no_target()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"routing_rules\":[{\"id\":\"default\",\"then\":{\"action\":\"web\",\"url\":\"https://a.example/r\"}}]}\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject row = Assert.Single(ToolTestSupport.BulkRows(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        Assert.Equal(string.Empty, (string?)row["link"]?["target_url"]);
    }

    [Fact]
    public async Task Two_rows_with_one_ref_are_refused()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.ndjson",
            "{\"ref\":\"a\",\"link\":{\"target_url\":\"https://a.example/1\"}}\n"
                + "{\"target_url\":\"https://a.example/2\"}\n"
                + "{\"ref\":\"a\",\"link\":{\"target_url\":\"https://a.example/3\"}}\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ ref \"a\" appears on rows 1 and 3.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Csv_columns_become_the_members_of_the_link()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.Answer(HttpMethod.Get, ToolTestSupport.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        string csv = "id,Target_URL,slug,title,tags,domain,template,starts_at,utm_source,utm_content,og_title,og_image_url,is_active,ref,status\r\n"
            + "1,https://a.example/1,spring,\"Sale, \"\"big\"\"\",q4; promo,go.example.com,Autumn,2026-12-24T18:00,news,,\"Big\r\nsale\",https://a.example/i.png,FALSE,s1,active\r\n";
        string file = cli.WriteFile("links.csv", new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray());

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest bulk = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
        Assert.Equal(
            "{\"ref\":\"s1\",\"link\":{\"target_url\":\"https://a.example/1\",\"slug\":\"spring\",\"title\":\"Sale, \\\"big\\\"\","
                + "\"tags\":[\"q4\",\"promo\"],\"starts_at\":\"2026-12-24T18:00:00.0000000+00:00\",\"utm\":{\"utm_source\":\"news\"},"
                + "\"og\":{\"title\":\"Big\\r\\nsale\",\"image_url\":\"https://a.example/i.png\"},\"is_active\":false,"
                + "\"domain_id\":\"" + LinkFixtures.DomainId + "\",\"campaign_id\":\"" + LinkFixtures.TemplateId + "\"}}\n",
            bulk.Body);
        Assert.Equal("· Ignored columns: id, status.", cli.StdoutLines[0]);
    }

    [Fact]
    public async Task Csv_rows_are_numbered_by_record_and_a_short_record_or_a_bad_value_is_invalid()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile(
            "links.csv",
            "target_url,title,is_active,expires_at,domain\n"
                + "https://a.example/1,\"two\nlines\",true,,\n"
                + "https://a.example/2,short\n"
                + "\n"
                + "https://a.example/3,x,maybe,,\n"
                + "https://a.example/4,x,,soon,\n"
                + "https://a.example/5,x,,,unknown.example\n");

        int exit = await cli.RunAsync("links", "import", file, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal([2, 3, 5, 6, 7], results.Select(result => (int)result["row"]!));
        Assert.Equal(["created", "invalid", "invalid", "invalid", "invalid"], results.Select(result => (string)result["status"]!));
        Assert.Equal("The row has 2 values, but the header has 5 columns.", (string?)results[1]["detail"]);
        Assert.Equal("The value of is_active must be true or false.", (string?)results[2]["detail"]);
        Assert.StartsWith("expires_at: \"soon\" is not a date and time.", (string?)results[3]["detail"], StringComparison.Ordinal);
        Assert.Equal("unknown.example is not a domain of this workspace.", (string?)results[4]["detail"]);
    }

    [Fact]
    public async Task A_csv_time_outside_the_calendar_in_the_local_zone_marks_only_its_row_invalid()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");
        string file = cli.WriteFile(
            "links.csv",
            "target_url,starts_at\n"
                + "https://a.example/1,0001-01-01\n"
                + "https://a.example/2,2026-12-24\n");

        int exit = await cli.RunAsync("links", "import", file, "--json");

        Assert.Equal(ExitCodes.InvalidData, exit);
        List<JsonObject> results = Results(cli);
        Assert.Equal(["invalid", "created"], results.Select(result => (string)result["status"]!));
        Assert.Equal(
            "starts_at: \"0001-01-01\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            (string?)results[0]["detail"]);
        Assert.Equal(["row-3"], ToolTestSupport.Refs(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
    }

    [Fact]
    public async Task An_unknown_csv_column_is_refused_before_sending()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", "target_url,colour\nhttps://a.example/1,red\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.StartsWith("✗ Unknown column \"colour\". Columns: target_url, slug, title, description, domain,", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Contains("og_site_name, og_type, og_twitter_card, is_active, ref.", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath));
    }

    [Fact]
    public async Task Standard_input_needs_the_format_and_is_read_as_bytes()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        cli.StdinBytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("{\"target_url\":\"https://a.example/ü\"}\n")).ToArray();

        int refused = await cli.RunAsync("links", "import", "-");
        int exit = await cli.RunAsync("links", "import", "-", "--format", "NDJSON");

        Assert.Equal(ExitCodes.Usage, refused);
        Assert.Equal("✗ Name the format with --format ndjson or --format csv.", cli.StderrLines[0]);
        Assert.Equal(ExitCodes.Success, exit);
        JsonObject row = Assert.Single(ToolTestSupport.BulkRows(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath))));
        Assert.Equal("https://a.example/ü", (string?)row["link"]?["target_url"]);
    }

    [Theory]
    [InlineData(new[] { "--format", "xml" }, "--format must be ndjson or csv.")]
    [InlineData(new[] { "--batch-size", "0" }, "--batch-size must be between 1 and 10000.")]
    [InlineData(new[] { "--batch-size", "10001" }, "--batch-size must be between 1 and 10000.")]
    [InlineData(new[] { "--retry-unknown" }, "--retry-unknown needs --resume.")]
    public async Task Options_are_checked_before_the_input_is_read(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["links", "import", Path.Combine(cli.ScratchPath, "missing.ndjson"), .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_file_name_without_a_known_extension_needs_the_format()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string file = cli.WriteFile("links.txt", "{}\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Name the format with --format ndjson or --format csv.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_links_list_csv_export_imports_every_value_as_the_export_before_neutralization_did()
    {
        JsonObject[] links =
        [
            ExportedLink("-sale", "-50% off", "-a", "b"),
            ExportedLink("spaced", " =x"),
            ExportedLink("semicolon", "a;=b"),
            ExportedLink("quoted", "a;\"=b"),
        ];
        string export;
        using (CliHarness exporter = new())
        {
            await exporter.SeedSignedInAsync();
            exporter.Answer(HttpMethod.Get, ToolTestSupport.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(links));
            Assert.Equal(ExitCodes.Success, await exporter.RunAsync("links", "list", "--output", "csv"));
            export = exporter.Stdout;
        }

        Assert.All(
            ["'-sale", "'-50% off", "'-a;b", "' =x", "a;'=b", "\"a;'\"\"=b\""],
            cell => Assert.Contains("," + cell + ",", export, StringComparison.Ordinal));

        // What links list --output csv wrote before its cells were neutralized: the same values, quoted where needed.
        string before = "domain,slug,title,target_url,tags\r\n"
            + "go.example.com,-sale,-50% off," + LinkFixtures.TargetUrl + ",-a;b\r\n"
            + "go.example.com,spaced,\" =x\"," + LinkFixtures.TargetUrl + ",\r\n"
            + "go.example.com,semicolon,a;=b," + LinkFixtures.TargetUrl + ",\r\n"
            + "go.example.com,quoted,\"a;\"\"=b\"," + LinkFixtures.TargetUrl + ",\r\n";

        string imported = await ImportedBodyAsync(export);

        Assert.Equal(await ImportedBodyAsync(before), imported);
        List<JsonObject> rows = imported
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Assert.IsType<JsonObject>(JsonNode.Parse(line)))
            .ToList();
        Assert.Equal("-sale", (string?)rows[0]["link"]?["slug"]);
        Assert.Equal("-50% off", (string?)rows[0]["link"]?["title"]);
        Assert.Equal(["-a", "b"], Assert.IsType<JsonArray>(rows[0]["link"]?["tags"]).Select(tag => (string?)tag));
        Assert.Equal("=x", (string?)rows[1]["link"]?["title"]);
        Assert.Equal("a;=b", (string?)rows[2]["link"]?["title"]);
        Assert.Equal("a;\"=b", (string?)rows[3]["link"]?["title"]);
    }

    [Fact]
    public async Task A_csv_cell_that_begins_with_a_quote_before_a_formula_start_loses_that_quote()
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", "target_url,title,tags\nhttps://a.example/1,'=x,a;'-b\nhttps://a.example/2,it's,'q4\n");

        int exit = await cli.RunAsync("links", "import", file);

        Assert.Equal(ExitCodes.Success, exit);
        List<JsonObject> rows = ToolTestSupport.BulkRows(Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)));
        Assert.Equal("=x", (string?)rows[0]["link"]?["title"]);
        Assert.Equal(["a", "-b"], Assert.IsType<JsonArray>(rows[0]["link"]?["tags"]).Select(tag => (string?)tag));
        Assert.Equal("it's", (string?)rows[1]["link"]?["title"]);
        Assert.Equal(["'q4"], Assert.IsType<JsonArray>(rows[1]["link"]?["tags"]).Select(tag => (string?)tag));
    }

    private static JsonObject ExportedLink(string slug, string title, params string[] tags)
    {
        JsonObject link = LinkFixtures.LinkObject(slug);
        link["title"] = title;
        link["tags"] = new JsonArray(tags.Select(tag => (JsonNode?)tag).ToArray());
        return link;
    }

    private static async Task<string> ImportedBodyAsync(string csv)
    {
        using CliHarness cli = new();
        await SetUpAsync(cli);
        string file = cli.WriteFile("links.csv", csv);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("links", "import", file));
        string? body = Assert.Single(cli.RequestsTo(HttpMethod.Post, ToolTestSupport.BulkPath)).Body;
        Assert.NotNull(body);
        return body;
    }

    private static async Task SetUpAsync(CliHarness cli)
    {
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        ToolTestSupport.AnswerBulkCreated(cli);
    }

    private static List<JsonObject> Results(CliHarness cli) =>
        Assert.IsType<JsonArray>(JsonNode.Parse(cli.Stdout)).Select(item => Assert.IsType<JsonObject>(item)).ToList();
}
