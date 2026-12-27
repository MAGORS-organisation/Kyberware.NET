using System.Net;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkGetTests
{
    private const string LinksPath = "/api/v1/links";

    private const string DomainsPath = "/api/v1/domains";

    private const string TemplatePath = "/api/v1/campaigns/" + LinkFixtures.TemplateId;

    [Fact]
    public async Task A_link_without_rules_says_what_it_answers()
    {
        // The API stores no such link, but it also answers so when it cannot read the stored rules.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject link = FullLink();
        link["routing_rules"] = new JsonArray();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        cli.Answer(HttpMethod.Get, TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["", "Routing", "  No rules: the link answers 404."], cli.StdoutLines[^3..]);
    }

    [Fact]
    public async Task A_slug_shows_every_row_in_order_and_the_routing_rules()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(FullLink()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        cli.Answer(HttpMethod.Get, TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(
            [
                "Link", "ID", "Title", "Description", "Status", "Target URL", "Deep link path", "Tags", "Template", "UTM", "Open Graph",
                "Starts", "Expires", "Expired URL", "QR code", "Version", "Created", "Updated",
            ],
            lines.Take(18).Select(line => line.Split("  ")[0]).ToArray());
        Assert.Equal(["", "Routing", "  1. everyone → web https://shop.example.com/autumn"], lines[18..]);
        Assert.Equal(LinkFixtures.ShortLink, cli.DetailValue("Link"));
        Assert.Equal(LinkFixtures.LinkId, cli.DetailValue("ID"));
        Assert.Equal("Autumn sale", cli.DetailValue("Title"));
        Assert.Equal("Autumn campaign", cli.DetailValue("Description"));
        Assert.Equal("active", cli.DetailValue("Status"));
        Assert.Equal(LinkFixtures.TargetUrl, cli.DetailValue("Target URL"));
        Assert.Equal("/campaign/autumn", cli.DetailValue("Deep link path"));
        Assert.Equal("q4, sale", cli.DetailValue("Tags"));
        Assert.Equal("Autumn (" + LinkFixtures.TemplateId + ")", cli.DetailValue("Template"));
        Assert.Equal("utm_campaign=autumn, utm_source=newsletter", cli.DetailValue("UTM"));
        Assert.Equal(
            "title: Autumn · description: Big sale · image: https://cdn.example.com/autumn.png · site name: Shop · type: website · twitter card: summary",
            cli.DetailValue("Open Graph"));
        Assert.Equal("2026-11-25 08:00", cli.DetailValue("Starts"));
        Assert.Equal("2026-12-31 23:00", cli.DetailValue("Expires"));
        Assert.Equal("https://shop.example.com/", cli.DetailValue("Expired URL"));
        Assert.Null(cli.DetailValue("Quarantined"));
        Assert.Equal("https://go.example.com/autumn/qr", cli.DetailValue("QR code"));
        Assert.Equal("3", cli.DetailValue("Version"));
        Assert.Equal("2026-11-20 10:00", cli.DetailValue("Created"));
        Assert.Equal("2026-11-28 09:30", cli.DetailValue("Updated"));
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Absent_values_show_a_dash_and_times_follow_the_local_zone()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("-", cli.DetailValue("Description"));
        Assert.Equal("-", cli.DetailValue("Tags"));
        Assert.Equal("-", cli.DetailValue("Template"));
        Assert.Equal("-", cli.DetailValue("UTM"));
        Assert.Equal("-", cli.DetailValue("Open Graph"));
        Assert.Equal("-", cli.DetailValue("Starts"));
        Assert.Equal("2026-11-28 11:30", cli.DetailValue("Updated"));
    }

    [Theory]
    [InlineData(LinkFixtures.LinkId)]
    [InlineData(LinkFixtures.ShortLink)]
    [InlineData(LinkFixtures.ShortUrl)]
    public async Task A_link_is_found_by_its_id_or_its_short_url(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", reference);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.ShortLink, cli.DetailValue("Link"));
        bool byId = reference == LinkFixtures.LinkId;
        Assert.Equal(byId ? 1 : 0, cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath).Count);
        Assert.Equal(byId ? 0 : 1, cli.RequestsTo(HttpMethod.Get, LinksPath).Count);
    }

    [Fact]
    public async Task A_deleted_template_shows_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(FullLink()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.TemplateId + " (deleted)", cli.DetailValue("Template"));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, TemplatePath));
    }

    [Fact]
    public async Task A_template_the_key_may_not_read_shows_its_id_alone()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(FullLink()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        cli.AnswerStatus(TemplatePath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.TemplateId, cli.DetailValue("Template"));
    }

    [Fact]
    public async Task A_quarantined_link_shows_when_and_warns_what_the_edge_answers()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject link = LinkFixtures.LinkObject();
        link["quarantined_at"] = "2026-11-29T10:00:00+00:00";
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("quarantined", cli.DetailValue("Status"));
        Assert.Equal("2026-11-29 10:00", cli.DetailValue("Quarantined"));
        Assert.Equal(
            ["! The link is quarantined because of an abuse report, so the edge answers 410 Gone to every client."],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_switched_off_domain_warns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject(isActive: false)));

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["! The domain go.example.com is switched off, so the edge answers 404 for this link."], cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_gets_no_domain_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.AnswerStatus(DomainsPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("links", "get", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.ShortLink, cli.DetailValue("Link"));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Json_prints_the_link_as_the_server_returned_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(FullLink()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode link = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(LinkFixtures.LinkId, link["id"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.TemplateId, link["campaign_id"]!.GetValue<string>());
        Assert.Equal("summary", link["og"]!["twitter_card"]!.GetValue<string>());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, TemplatePath));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject()));

        int exit = await cli.RunAsync("links", "get", "autumn", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,domain,slug,short_url,title,target_url,status,routing,tags,created_at,updated_at",
                LinkFixtures.LinkId + ",go.example.com,autumn,https://go.example.com/autumn,Autumn sale,https://shop.example.com/autumn,"
                    + "active,web,,2026-11-20T10:00:00.0000000+00:00,2026-11-28T09:30:00.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task An_unknown_slug_exits_with_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page());

        int exit = await cli.RunAsync("links", "get", "winter");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal("✗ There is no link with the slug winter.", cli.StderrLines[0]);
        Assert.Empty(cli.Stdout);
    }

    /// <summary>The fixture link with every optional member set.</summary>
    private static JsonObject FullLink()
    {
        JsonObject link = LinkFixtures.LinkObject();
        link["description"] = "Autumn campaign";
        link["deeplink_path"] = "/campaign/autumn";
        link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"sale");
        link["utm"] = new JsonObject { ["utm_source"] = "newsletter", ["utm_campaign"] = "autumn" };
        link["og"] = new JsonObject
        {
            ["title"] = "Autumn",
            ["description"] = "Big sale",
            ["image_url"] = "https://cdn.example.com/autumn.png",
            ["site_name"] = "Shop",
            ["type"] = "website",
            ["twitter_card"] = "summary",
        };
        link["campaign_id"] = LinkFixtures.TemplateId;
        link["starts_at"] = "2026-11-25T08:00:00+00:00";
        link["expires_at"] = "2026-12-31T23:00:00+00:00";
        link["expired_url"] = "https://shop.example.com/";
        return link;
    }
}
