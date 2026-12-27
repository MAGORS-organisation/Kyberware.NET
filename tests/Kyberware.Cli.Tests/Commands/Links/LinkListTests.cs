using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkListTests
{
    private const string LinksPath = "/api/v1/links";

    [Fact]
    public async Task A_table_lists_the_links_with_a_footer_that_names_the_next_steps()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject(), Winter()));

        int exit = await cli.RunAsync("links", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("include_quarantined=true&limit=50", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        string[] lines = cli.StdoutLines;
        Assert.Equal(4, lines.Length);
        Assert.Equal(["Link", "Title", "Routing", "Status", "Updated"], Cells(lines[0]));
        Assert.Equal(["go.example.com/autumn", "Autumn sale", "web", "active", "2026-11-28 09:30"], Cells(lines[1]));
        Assert.Equal(["go.example.com/winter", "Winter sale", "web", "archived", "2026-11-28 09:30"], Cells(lines[2]));
        Assert.Equal("· 2 links · details: kyberware links get autumn · for scripts: --json", lines[3]);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_footer_names_the_short_link_when_the_rows_span_several_domains()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject other = LinkFixtures.LinkObject("winter", LinkFixtures.OtherLinkId, LinkFixtures.OtherHost, LinkFixtures.OtherDomainId);
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject(), other));

        int exit = await cli.RunAsync("links", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 2 links · details: kyberware links get go.example.com/autumn · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task One_link_is_counted_in_the_singular()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));

        int exit = await cli.RunAsync("links", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 link · details: kyberware links get autumn · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task Json_is_an_array_of_the_wire_objects_without_a_footer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject(), Winter()));

        int exit = await cli.RunAsync("links", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray links = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(2, links.Count);
        Assert.Equal(LinkFixtures.LinkId, links[0]!["id"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.ShortUrl, links[0]!["short_url"]!.GetValue<string>());
        Assert.Equal("default", links[0]!["routing_rules"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("winter", links[1]!["slug"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_has_the_link_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject link = LinkFixtures.LinkObject();
        link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"sale");
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));

        int exit = await cli.RunAsync("links", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,domain,slug,short_url,title,target_url,status,routing,tags,created_at,updated_at",
                LinkFixtures.LinkId + ",go.example.com,autumn,https://go.example.com/autumn,Autumn sale,https://shop.example.com/autumn,"
                    + "active,web,q4;sale,2026-11-20T10:00:00.0000000+00:00,2026-11-28T09:30:00.0000000+00:00",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task The_limit_warns_in_every_format_when_the_server_has_more(string format)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject(), Winter()], "cursor-2"));

        int exit = await cli.RunAsync("links", "list", "--limit", "2", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("include_quarantined=true&limit=2", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        Assert.Equal(["! Showing the first 2 links. Add --all or a larger --limit to see more."], cli.StderrLines);
        if (format == "table")
        {
            Assert.Equal("· details: kyberware links get autumn · for scripts: --json", cli.StdoutLines[^1]);
        }
        else
        {
            Assert.DoesNotContain("details:", cli.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_limit_also_stops_in_the_middle_of_a_filtered_page()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            LinksPath,
            HttpStatusCode.OK,
            LinkFixtures.Page(LinkFixtures.LinkObject(), LinkFixtures.LinkObject("spring", LinkFixtures.OtherLinkId)));

        int exit = await cli.RunAsync("links", "list", "--status", "active", "--limit", "1");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("is_active=true&limit=200", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        Assert.Equal(["! Showing the first link. Add --all or a larger --limit to see more."], cli.StderrLines);
        Assert.Equal(3, cli.StdoutLines.Length);
        Assert.Equal("go.example.com/autumn", Cells(cli.StdoutLines[1])[0]);
    }

    [Fact]
    public async Task All_reads_every_page_and_resends_the_filters_with_the_cursor()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            LinksPath,
            request => request.RequestUri!.Query.Contains("cursor=cursor-2", StringComparison.Ordinal)
                ? CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(Winter()))
                : CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2")));

        int exit = await cli.RunAsync("links", "list", "--all", "--tag", "q4");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, LinksPath);
        Assert.Equal(2, requests.Count);
        Assert.Equal("tags=q4&include_quarantined=true&limit=200", LinkTestSupport.Query(requests[0]));
        Assert.Equal("tags=q4&include_quarantined=true&limit=200&cursor=cursor-2", LinkTestSupport.Query(requests[1]));
        Assert.Equal("· 2 links · details: kyberware links get autumn · for scripts: --json", cli.StdoutLines[^1]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_limit_over_one_page_asks_the_next_page_for_the_rest_only_and_stops_there()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            LinksPath,
            request => request.RequestUri!.Query.Contains("cursor=cursor-2", StringComparison.Ordinal)
                ? CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(Links(50), "cursor-3"))
                : CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(Links(200), "cursor-2")));

        int exit = await cli.RunAsync("links", "list", "--limit", "250", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, LinksPath);
        Assert.Equal(2, requests.Count);
        Assert.Equal("include_quarantined=true&limit=200", LinkTestSupport.Query(requests[0]));
        Assert.Equal("include_quarantined=true&limit=50&cursor=cursor-2", LinkTestSupport.Query(requests[1]));
        Assert.Equal(250, JsonNode.Parse(cli.Stdout)!.AsArray().Count);
        Assert.Equal(["! Showing the first 250 links. Add --all or a larger --limit to see more."], cli.StderrLines);
    }

    [Fact]
    public async Task The_limit_and_all_cannot_be_combined()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "list", "--all", "--limit", "10");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --limit or --all, not both.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100001")]
    public async Task A_limit_out_of_range_is_refused(string limit)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "list", "--limit", limit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --limit must be between 1 and 100000.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_filters_become_query_parameters_after_the_domain_and_template_are_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, "/api/v1/domains", HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        cli.Answer(HttpMethod.Get, "/api/v1/links/templates", HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page());

        int exit = await cli.RunAsync(
            "links", "list", "--search", "sale", "--tag", "q4", "--tag", "black-friday,", "--domain", "GO.example.com", "--template", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "search=sale&tags=q4%2Cblack-friday&domain_id=" + LinkFixtures.DomainId + "&campaign_id=" + LinkFixtures.TemplateId
                + "&include_quarantined=true&limit=50",
            LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        Assert.Equal(["· No links match."], cli.StdoutLines);
    }

    [Fact]
    public async Task An_empty_workspace_says_how_to_create_a_link()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page());

        int exit = await cli.RunAsync("links", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no links yet. Create one with `kyberware links create <url>`."], cli.StdoutLines);
    }

    [Theory]
    [InlineData("active", "is_active=true&limit=200", "autumn")]
    [InlineData("scheduled", "is_active=true&limit=200", "later")]
    [InlineData("expired", "is_active=true&limit=200", "over")]
    [InlineData("archived", "is_active=false&limit=200", "winter")]
    [InlineData("QUARANTINED", "include_quarantined=true&limit=200", "held")]
    public async Task A_status_is_asked_from_the_server_and_checked_on_every_link(string status, string query, string listed)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(StatusLinks()));

        int exit = await cli.RunAsync("links", "list", "--status", status, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(query, LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        JsonArray links = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(new[] { listed }, links.Select(link => link!["slug"]!.GetValue<string>()).ToArray());
    }

    [Fact]
    public async Task An_unknown_status_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "list", "--status", "paused");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --status must be active, scheduled, expired, archived or quarantined.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_search_with_server_wildcards_is_checked_on_every_link()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(
            HttpMethod.Get,
            LinksPath,
            HttpStatusCode.OK,
            LinkFixtures.Page(LinkFixtures.LinkObject("a_b"), LinkFixtures.LinkObject("axb", LinkFixtures.OtherLinkId)));

        int exit = await cli.RunAsync("links", "list", "--search", "a_b", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("search=a_b&include_quarantined=true&limit=200", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
        JsonArray links = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(new[] { "a_b" }, links.Select(link => link!["slug"]!.GetValue<string>()).ToArray());
    }

    [Fact]
    public async Task An_unknown_domain_exits_with_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, "/api/v1/domains", HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "list", "--domain", "other.example.com");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ other.example.com is not a domain of this workspace.", cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, LinksPath));
    }

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    private static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A page's worth of distinct links on the fixture domain.</summary>
    private static JsonObject[] Links(int count) =>
        Enumerable.Range(1, count)
            .Select(number => LinkFixtures.LinkObject(
                "link-" + number.ToString(CultureInfo.InvariantCulture),
                (7319422148110589953L + number).ToString(CultureInfo.InvariantCulture)))
            .ToArray();

    /// <summary>An archived link on the fixture domain.</summary>
    private static JsonObject Winter()
    {
        JsonObject link = LinkFixtures.LinkObject("winter", LinkFixtures.OtherLinkId);
        link["title"] = "Winter sale";
        link["is_active"] = false;
        return link;
    }

    /// <summary>One link of every status at the harness's clock (2026-12-01T12:00Z).</summary>
    private static JsonObject[] StatusLinks()
    {
        JsonObject active = LinkFixtures.LinkObject("autumn", "1");
        JsonObject scheduled = LinkFixtures.LinkObject("later", "2");
        scheduled["starts_at"] = "2026-12-24T00:00:00+00:00";
        JsonObject expired = LinkFixtures.LinkObject("over", "3");
        expired["expires_at"] = "2026-11-30T00:00:00+00:00";
        JsonObject archived = LinkFixtures.LinkObject("winter", "4");
        archived["is_active"] = false;
        JsonObject quarantined = LinkFixtures.LinkObject("held", "5");
        quarantined["quarantined_at"] = "2026-11-29T00:00:00+00:00";
        return [active, scheduled, expired, archived, quarantined];
    }
}
