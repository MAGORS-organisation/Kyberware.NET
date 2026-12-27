using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkVersionsTests
{
    private const string LinksPath = "/api/v1/links";

    private const string VersionsPath = LinkFixtures.LinkPath + "/versions";

    private const string ActorId = "0193a7c2-5b1e-7c3d-9f00-1234567890ab";

    private const string Rules =
        """[{"id":"ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","store_url":"https://apps.apple.com/app/id123456789","interstitial":"auto"}},{"id":"default","then":{"action":"web","url":"https://shop.example.com/autumn","interstitial":"auto"}}]""";

    [Fact]
    public async Task The_versions_are_listed_newest_first()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        AnswerVersions(cli, 5, 4, 3);

        int exit = await cli.RunAsync("links", "versions", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("limit=50", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, VersionsPath))));
        string[] lines = cli.StdoutLines;
        Assert.Equal(4, lines.Length);
        Assert.Equal(["Version", "Changed", "By", "Note"], Cells(lines[0]));
        Assert.Equal(["5", "2026-11-28 09:30", "567890ab", "Note 5"], Cells(lines[1]));
        Assert.Equal(["4", "2026-11-27 09:30", "567890ab", "Note 4"], Cells(lines[2]));
        Assert.Equal(["3", "2026-11-26 09:30", "567890ab", "-"], Cells(lines[3]));
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_by_column_shows_the_end_of_the_actor_id_which_tells_actors_of_the_same_minute_apart()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        JsonObject byKey = Version(3);
        byKey["changed_by"] = "01a22e01-b3c4-7a11-9e55-0123456789ab";
        JsonObject bySystem = Version(1);
        _ = bySystem.Remove("changed_by");
        cli.Answer(
            HttpMethod.Get,
            VersionsPath,
            HttpStatusCode.OK,
            Versions(byKey, Version(2, actor: "01a22e01-ae20-7fb6-8b2d-ad1f933210c1"), bySystem));

        int exit = await cli.RunAsync("links", "versions", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal("456789ab", Cells(lines[1])[2]);
        Assert.Equal("933210c1", Cells(lines[2])[2]);
        Assert.Equal("-", Cells(lines[3])[2]);
    }

    [Fact]
    public async Task Without_a_limit_the_newest_50_versions_are_shown_and_older_ones_are_named()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.AnswerPages(VersionsPath, Newest(51));

        int exit = await cli.RunAsync("links", "versions", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(52, lines.Length);
        Assert.Equal("51", Cells(lines[1])[0]);
        Assert.Equal("2", Cells(lines[50])[0]);
        Assert.Equal("· There are older versions. Show more with --limit, at most 500.", lines[51]);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData(500, null)]
    [InlineData(501, "· There are older versions. Show one of them with --version <n>.")]
    public async Task A_limit_above_a_page_reads_more_than_one_page(int count, string? note)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.AnswerPages(VersionsPath, Newest(count));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--limit", "500");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(note is null ? 501 : 502, lines.Length);
        Assert.Equal((count - 499).ToString(CultureInfo.InvariantCulture), Cells(lines[500])[0]);
        if (note is not null)
        {
            Assert.Equal(note, lines[^1]);
        }

        Assert.Equal(
            ["limit=200", "limit=200", "limit=100"],
            cli.RequestsTo(HttpMethod.Get, VersionsPath).Select(request => LinkTestSupport.Query(request).Split('&')[0]).ToArray());
    }

    [Fact]
    public async Task The_limit_is_sent_and_the_server_may_return_fewer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        AnswerVersions(cli, 3, 2, 1);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--limit", "100");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("limit=100", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, VersionsPath))));
        Assert.Equal(4, cli.StdoutLines.Length);
        Assert.DoesNotContain("older", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("501")]
    public async Task A_limit_out_of_range_is_refused(string limit)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "versions", "autumn", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --limit must be between 1 and 500.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Help_names_the_default_and_the_largest_limit()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "versions", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        string help = string.Join(' ', cli.StdoutLines.Select(line => line.Trim()));
        Assert.Contains("Show at most this many versions, from 1 to 500. Default: 50.", help, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_limit_and_a_version_cannot_be_combined()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "versions", "autumn", "--limit", "10", "--version", "2");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --limit or --version, not both.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_version_shows_the_values_and_rules_of_its_snapshot()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.Answer(
            HttpMethod.Get,
            VersionsPath,
            HttpStatusCode.OK,
            Versions(Version(5), Version(4), Version(3)));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "4");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("limit=200", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, VersionsPath))));
        Assert.Equal("4", cli.DetailValue("Version"));
        Assert.Equal("2026-11-27 09:30", cli.DetailValue("Changed"));
        Assert.Equal(ActorId, cli.DetailValue("By"));
        Assert.Equal("Note 4", cli.DetailValue("Note"));
        Assert.Equal("Autumn sale", cli.DetailValue("Title"));
        Assert.Equal(LinkFixtures.TargetUrl, cli.DetailValue("Target URL"));
        Assert.Equal("-", cli.DetailValue("Deep link path"));
        Assert.Equal("q4, sale", cli.DetailValue("Tags"));
        Assert.Equal("utm_source=newsletter", cli.DetailValue("UTM"));
        Assert.Equal("yes", cli.DetailValue("Active"));
        Assert.Equal("-", cli.DetailValue("Starts"));
        Assert.Equal("2026-12-31 23:00", cli.DetailValue("Expires"));
        Assert.Equal("-", cli.DetailValue("Expired URL"));
        Assert.Equal(
            [
                "",
                "Routing",
                "  1. platform ios → app or store https://apps.apple.com/app/id123456789",
                "  2. everyone else → web https://shop.example.com/autumn",
            ],
            cli.StdoutLines[^4..]);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("table", "Version  4", "Changed  2026-11-27 09:30", "By       " + ActorId, "Note     Note 4")]
    [InlineData(
        "csv",
        "version,changed_at,changed_by,change_note,title,target_url,deeplink_path,tags,utm,is_active,starts_at,expires_at,expired_url,routing",
        "4,2026-11-27T09:30:00.0000000+00:00," + ActorId + ",Note 4,,,,,,,,,,")]
    public async Task A_version_without_its_values_says_so(string format, params string[] lines)
    {
        // The server leaves the snapshot out when it cannot read what is stored.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        JsonObject version = Version(4);
        _ = version.Remove("snapshot");
        cli.Answer(HttpMethod.Get, VersionsPath, HttpStatusCode.OK, Versions(Version(5), version));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "4", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(lines, cli.StdoutLines);
        Assert.Equal(["! The stored values of this version cannot be read."], cli.StderrLines);
    }

    [Fact]
    public async Task A_version_without_rules_says_what_the_link_answered()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        JsonObject version = Version(4);
        version["snapshot"]!["routing_rules"] = new JsonArray();
        cli.Answer(HttpMethod.Get, VersionsPath, HttpStatusCode.OK, Versions(Version(5), version));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "4");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["", "Routing", "  No rules: the link answers 404."], cli.StdoutLines[^3..]);
    }

    [Fact]
    public async Task The_row_of_the_database_that_an_older_server_sends_is_not_shown_as_empty_values()
    {
        // Until 1.0.0-a3, the snapshot had a number as its id, and texts that held JSON.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        JsonObject version = Version(4);
        version["snapshot"] = new JsonObject
        {
            ["id"] = 7319422148110589953L,
            ["slug"] = LinkFixtures.Slug,
            ["target_url"] = LinkFixtures.TargetUrl,
            ["routing_rules"] = Rules,
            ["utm"] = "{}",
            ["version"] = 4,
        };
        cli.Answer(HttpMethod.Get, VersionsPath, HttpStatusCode.OK, Versions(version));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "4");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.EndsWith("with a response this version of the CLI cannot read.", cli.StderrLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_version_newer_than_the_newest_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        AnswerVersions(cli, 5, 4, 3);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "9");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ Link go.example.com/autumn has only 5 versions.", "  `kyberware links versions autumn` lists them."],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_version_that_the_link_does_not_have_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        AnswerVersions(cli, 5, 4, 3);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "2");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ Link go.example.com/autumn has no version 2.", "  `kyberware links versions autumn` lists them."],
            cli.StderrLines);
    }

    [Theory]
    [InlineData(601, 1)]
    [InlineData(402, 1)] // The last version of a page.
    [InlineData(401, 2)]
    [InlineData(1, 4)]
    public async Task Each_version_is_found_and_no_page_after_it_is_read(int version, int requests)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.AnswerPages(VersionsPath, Newest(601));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", version.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(version.ToString(CultureInfo.InvariantCulture), cli.DetailValue("Version"));
        Assert.Equal(requests, cli.RequestsTo(HttpMethod.Get, VersionsPath).Count);
    }

    [Theory]
    [InlineData("700", 1, "✗ Link go.example.com/autumn has only 601 versions.")]
    [InlineData("300", 2, "✗ Link go.example.com/autumn has no version 300.")]
    public async Task A_version_that_does_not_exist_ends_the_reading_at_its_place(string version, int requests, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.AnswerPages(VersionsPath, [.. Newest(601).Where(item => item["version"]!.GetValue<int>() != 300)]);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", version);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Equal(requests, cli.RequestsTo(HttpMethod.Get, VersionsPath).Count);
    }

    [Fact]
    public async Task Json_prints_the_versions_as_the_server_returned_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        cli.AnswerPages(VersionsPath, [Version(5), Version(4), Version(3)]);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--limit", "2", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray versions = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(2, versions.Count);
        JsonNode snapshot = versions[0]!["snapshot"]!;
        Assert.Equal(Rules, snapshot["routing_rules"]!.ToJsonString());
        Assert.Equal(LinkFixtures.LinkId, snapshot["id"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.ShortUrl, snapshot["short_url"]!.GetValue<string>());
        Assert.Equal(["· There are older versions. Show more with --limit, at most 500."], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_the_version_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli);
        AnswerVersions(cli, 2, 1);

        int exit = await cli.RunAsync("links", "versions", "autumn", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "version,changed_at,changed_by,change_note",
                "2,2026-11-25T09:30:00.0000000+00:00," + ActorId + ",Note 2",
                "1,2026-11-24T09:30:00.0000000+00:00," + ActorId + ",",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Csv_of_one_version_has_snake_case_columns_and_the_server_times_in_iso_8601()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");
        AnswerLink(cli);
        cli.Answer(HttpMethod.Get, VersionsPath, HttpStatusCode.OK, Versions(Version(5), Version(4)));

        int exit = await cli.RunAsync("links", "versions", "autumn", "--version", "4", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "version,changed_at,changed_by,change_note,title,target_url,deeplink_path,tags,utm,is_active,starts_at,expires_at,expired_url,routing",
                "4,2026-11-27T09:30:00.0000000+00:00," + ActorId + ",Note 4,Autumn sale," + LinkFixtures.TargetUrl
                    + ",,q4;sale,utm_source=newsletter,true,,2026-12-31T23:00:00.0000000+00:00,,2 rules: ios → app or store",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    private static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Answers the slug search with the fixture link.</summary>
    private static void AnswerLink(CliHarness cli) =>
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));

    /// <summary>Answers the version list with versions of the given numbers, each with the default snapshot.</summary>
    private static void AnswerVersions(CliHarness cli, params int[] numbers) =>
        cli.Answer(HttpMethod.Get, VersionsPath, HttpStatusCode.OK, Versions(numbers.Select(number => Version(number)).ToArray()));

    /// <summary>Every version of a link that was changed often, newest first.</summary>
    private static JsonObject[] Newest(int count) => [.. Enumerable.Range(1, count).Reverse().Select(number => Version(number))];

    /// <summary>The answer of the version list.</summary>
    private static string Versions(params JsonObject[] versions) =>
        new JsonObject
        {
            ["items"] = new JsonArray(versions.Select(version => (JsonNode?)version).ToArray()),
        }.ToJsonString();

    /// <summary>
    /// One version: changed on 2026-11-23 plus its number in days at 09:30 UTC by <paramref name="actor"/>,
    /// noted <c>Note &lt;n&gt;</c> except versions 1 and 3.
    /// </summary>
    private static JsonObject Version(int number, string actor = ActorId)
    {
        JsonObject version = new()
        {
            ["version"] = number,
            ["changed_by"] = actor,
            ["changed_at"] = new DateTimeOffset(2026, 11, 23, 9, 30, 0, TimeSpan.Zero)
                .AddDays(number)
                .ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            ["snapshot"] = Snapshot(number),
        };
        if (number is not 1 and not 3)
        {
            version["change_note"] = "Note " + number.ToString(CultureInfo.InvariantCulture);
        }

        return version;
    }

    /// <summary>The link at a version, with the members of the link itself.</summary>
    private static JsonObject Snapshot(int version)
    {
        JsonObject link = LinkFixtures.LinkObject(version: version);
        link["routing_rules"] = JsonNode.Parse(Rules);
        link["utm"] = new JsonObject { ["utm_source"] = "newsletter" };
        link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"sale");
        link["expires_at"] = "2026-12-31T23:00:00+00:00";
        return link;
    }
}
