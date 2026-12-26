using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsQualityCommandTests
{
    private const string Heading = "Attribution quality · 2026-11-05 18:42 to 2026-12-05 18:42";

    private const string CountryRefusal =
        "✗ --country does not apply to stats quality: it counts installs, which carry no country. Leave --country out.";

    private const string BotsRefusal =
        "✗ --include-bots does not apply to stats quality: it counts installs, and bots only click. Leave --include-bots out.";

    [Fact]
    public async Task The_quality_is_the_example_of_the_spec()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());

        int exit = await cli.RunAsync("stats", "quality");

        Assert.Equal(ExitCodes.Success, exit);
        string[] groups = StatsTestSupport.Table(
            [false, true, false],
            ["Match", "Installs", "Share"],
            ["With certainty", "5,088", StatsTestSupport.Share(5088, 5088, 6523)],
            ["Estimated", "913", StatsTestSupport.Share(913, 5088, 6523)],
            ["Not matched", "522", StatsTestSupport.Share(522, 5088, 6523)]);
        string[] methods = StatsTestSupport.Table(
            [false, true, true],
            ["Method", "Installs", "Mean confidence"],
            ["install referrer", "3,902", "1.00"],
            ["estimate", "913", "0.71"],
            ["login", "801", "1.00"],
            ["none", "522", "0.00"],
            ["claim code", "250", "1.00"],
            ["direct open", "135", "1.00"]);
        string[] expected =
        [
            StatsFixtures.HeadingLine,
            string.Empty,
            Heading,
            .. groups,
            "· Estimated matches have a mean confidence of 0.71.",
            string.Empty,
            "By method",
            .. methods,
        ];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Equal(
            ["GET /api/v1/tenants/me", "GET /api/v1/analytics/attribution-quality?" + StatsFixtures.DefaultWindow],
            StatsFixtures.RequestLines(cli));
        StatsFixtures.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task The_shares_of_the_example_are_those_of_the_design()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());

        _ = await cli.RunAsync("stats", "quality");

        Assert.EndsWith("  78.0%", cli.StdoutLines[4], StringComparison.Ordinal);
        Assert.EndsWith("  14.0%", cli.StdoutLines[5], StringComparison.Ordinal);
        Assert.EndsWith("   8.0%", cli.StdoutLines[6], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_method_counts_as_not_matched_and_no_estimate_means_no_confidence_line()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.QualityWithUnknownMethod());

        int exit = await cli.RunAsync("stats", "quality");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.DoesNotContain(lines, line => line.StartsWith("· Estimated matches", StringComparison.Ordinal));
        Assert.Equal(["fingerprint (counted as not matched)", "10", "0.00"], StatsTestSupport.Cells(lines[^1]));
        Assert.Equal(["install referrer", "90", "1.00"], StatsTestSupport.Cells(lines[^2]));
        Assert.Equal(["Estimated", "0"], StatsTestSupport.Cells(lines[5]).Take(2).ToArray());
    }

    [Fact]
    public async Task The_platform_bot_sends_no_parameter_about_clicks()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());

        int exit = await cli.RunAsync("stats", "quality", "--platform", "bot");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "GET " + StatsFixtures.QualityPath + "?" + StatsFixtures.DefaultWindow + "&platform=bot",
            StatsFixtures.RequestLines(cli));
    }

    [Fact]
    public async Task No_installs_mean_nothing_to_match()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.EmptyQuality());

        int exit = await cli.RunAsync("stats", "quality");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [StatsFixtures.HeadingLine, string.Empty, Heading, "· No installs in this period, so there is nothing to match."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_link_says_that_hardly_any_installs_are_not_matched()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());

        int exit = await cli.RunAsync("stats", "quality", "--link", LinkFixtures.LinkId, "--platform", "android");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(Heading + " · link go.example.com/autumn · platform android", cli.StdoutLines[2]);
        Assert.Equal("· With --link, only installs attributed to that link are counted, so hardly any are not matched.", cli.StdoutLines[^1]);
        Assert.Equal(
            "GET /api/v1/analytics/attribution-quality?" + StatsFixtures.DefaultWindow + "&link_id=" + LinkFixtures.LinkId + "&platform=android",
            StatsFixtures.RequestLines(cli)[^1]);
    }

    [Fact]
    public async Task A_template_says_that_hardly_any_installs_are_not_matched()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "quality", "--template", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "· With --template, only installs attributed to links of that template are counted, so hardly any are not matched.",
            cli.StdoutLines[^1]);
    }

    [Theory]
    [InlineData(new[] { "--country", "SK" }, CountryRefusal)]
    [InlineData(new[] { "--include-bots" }, BotsRefusal)]
    [InlineData(new[] { "--include-bots", "--country", "SK" }, CountryRefusal)]
    public async Task The_hidden_click_filters_only_refuse_before_any_request(string[] options, string message)
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync(["stats", "quality", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal([message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_window_is_checked_before_the_hidden_options()
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "quality", "--to", "tomorrow", "--country", "SK");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.NotEqual(CountryRefusal, cli.StderrLines[0]);
    }

    [Fact]
    public async Task The_hidden_options_are_left_out_of_help()
    {
        using CliHarness cli = StatsFixtures.Harness();

        int exit = await cli.RunAsync("stats", "quality", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain("--country", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--include-bots", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--platform <platform>", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_quality_is_counted_exactly_even_far_back()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());

        int exit = await cli.RunAsync("stats", "quality", "--last", "90d", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["GET /api/v1/analytics/attribution-quality?from=2026-09-06T17:42:13Z&to=2026-12-05T17:42:13Z"],
            StatsFixtures.RequestLines(cli));
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("2026-09-06T17:42:13+00:00", (string?)document["from"]);
        Assert.Null(document["utc_days"]);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_json_document_carries_the_total_and_the_answer()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.ExampleQuality());

        int exit = await cli.RunAsync("stats", "quality", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode document = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal("2026-11-05T17:42:13+00:00", (string?)document["from"]);
        Assert.Equal("""{"include_bots":false}""", document["filters"]!.ToJsonString());
        Assert.Equal(6523, (long)document["installs"]!);
        Assert.Equal(5088, (long)document["quality"]!["deterministic"]!);
        Assert.Equal("\"average_probabilistic_confidence\": 0.71", StatsTestSupport.Member(cli.Stdout, "average_probabilistic_confidence"));
        Assert.Equal(6, document["quality"]!["by_match_type"]!.AsArray().Count);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task The_csv_has_one_row_per_method_with_its_group_and_the_period()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(cli, StatsFixtures.QualityPath, StatsFixtures.QualityWithUnknownMethod());

        int exit = await cli.RunAsync("stats", "quality", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        const string Period = "2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00,";
        Assert.Equal(
            [
                "from,to,match_type,group,count,average_confidence",
                Period + "install_referrer,deterministic,90,1.00",
                Period + "fingerprint,unmatched,10,0.00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_without_analytics_read_is_refused()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        StatsTestSupport.Refuse(cli, StatsFixtures.QualityPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("stats", "quality");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([StatsTestSupport.ReadAnalyticsMessage, StatsTestSupport.WhoamiHint], cli.StderrLines);
    }

    [Fact]
    public async Task An_unknown_template_is_not_found()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        cli.Answer(StatsFixtures.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));

        int exit = await cli.RunAsync("stats", "quality", "--template", "Spring");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ There is no template named \"Spring\".", cli.StderrLines[0]);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == StatsFixtures.QualityPath);
    }
}
