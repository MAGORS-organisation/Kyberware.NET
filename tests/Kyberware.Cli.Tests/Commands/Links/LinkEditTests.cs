using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkEditTests
{
    private const string LinksPath = "/api/v1/links";

    private const string IosStoreUrl = "https://apps.apple.com/app/id123456789";

    [Fact]
    public async Task Only_the_given_members_are_sent_with_the_note_and_a_fresh_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerPatch(cli, link => link["title"] = "New title");

        int exit = await cli.RunAsync("links", "edit", "autumn", "--title", "New title", "--note", "Renamed");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest patch = Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Equal("""{"title":"New title","change_note":"Renamed"}""", patch.Body);
        Assert.True(Guid.TryParseExact(patch.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(["✓ Link go.example.com/autumn updated, now version 4.", "· Changed: title."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task An_empty_value_clears_the_members_the_server_can_clear()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["description"] = "Autumn campaign";
        current["deeplink_path"] = "/campaign/autumn";
        current["expired_url"] = "https://shop.example.com/";
        AnswerLink(cli, current);
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--description", "", "--deeplink-path", "", "--expired-url", "");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            """{"description":"","deeplink_path":"","expired_url":""}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal("· Changed: description, deep link path, expired URL.", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task An_empty_time_and_an_empty_template_are_sent_as_null()
    {
        // The API has no empty time and no empty id, so only null removes them.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, ScheduledLink());
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--starts-at", "", "--expires-at", " ", "--template", "");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            """{"campaign_id":null,"starts_at":null,"expires_at":null}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal(["✓ Link go.example.com/autumn updated, now version 4.", "· Changed: template, start, expiry."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("--starts-at", "starts_at", "start time")]
    [InlineData("--expires-at", "expires_at", "expiry")]
    [InlineData("--template", "campaign_id", "template")]
    public async Task A_server_that_keeps_a_removed_value_is_an_error(string option, string member, string name)
    {
        // A server from before 1.0.0-b1 reads null as "no change" and answers 200.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, ScheduledLink());
        AnswerPatch(cli, link => link[member] = ScheduledLink()[member]!.DeepClone());

        int exit = await cli.RunAsync("links", "edit", "autumn", option, "");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The server did not remove the " + name + " of this link.", cli.StderrLines[0]);
        Assert.Equal("  " + KyberwareApiClient.OldServerHint, cli.StderrLines[1]);
        Assert.Empty(cli.StdoutLines);
    }

    [Fact]
    public async Task The_target_url_cannot_be_cleared()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "edit", "autumn", "--target-url", "");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ The target URL cannot be cleared.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Tags_are_removed_then_added_to_the_current_ones()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"sale");
        AnswerLink(cli, current);
        AnswerPatch(cli, link => link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"new"));

        int exit = await cli.RunAsync("links", "edit", "autumn", "--add-tag", "New", "--remove-tag", "SALE");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"tags":["q4","new"]}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal("· Changed: tags.", cli.StdoutLines[1]);
    }

    [Theory]
    [InlineData("", """{"tags":[]}""")]
    [InlineData(" B, a ,", """{"tags":["b","a"]}""")]
    public async Task Tags_replace_every_tag(string tags, string body)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["tags"] = new JsonArray((JsonNode?)"q4");
        AnswerLink(cli, current);
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--tags", tags);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
    }

    [Theory]
    [InlineData("--add-tag", "✗ Use either --tags or --add-tag, not both.")]
    [InlineData("--remove-tag", "✗ Use either --tags or --remove-tag, not both.")]
    public async Task Tags_exclude_add_and_remove(string option, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "edit", "autumn", "--tags", "q4", option, "sale");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Utm_is_cleared_before_it_is_set()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkWithUtm());
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--clear-utm", "--utm", "utm_campaign=x");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"utm":{"utm_campaign":"x"}}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
    }

    [Fact]
    public async Task Utm_is_removed_before_it_is_set_and_the_rest_is_kept()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkWithUtm());
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--remove-utm", "utm_source", "--utm-source", "y", "--remove-utm", "utm_medium");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject utm = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body!)!["utm"]!.AsObject();
        Assert.Single(utm);
        Assert.Equal("y", utm["utm_source"]!.GetValue<string>());
    }

    [Fact]
    public async Task Open_graph_fields_are_set_and_removed_on_the_current_metadata()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["og"] = new JsonObject { ["title"] = "A", ["description"] = "B" };
        AnswerLink(cli, current);
        AnswerPatch(cli, link => link["og"] = new JsonObject { ["title"] = "C" });

        int exit = await cli.RunAsync("links", "edit", "autumn", "--og-title", "C", "--og-description", "");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"og":{"title":"C"}}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal("· Changed: Open Graph.", cli.StdoutLines[1]);
    }

    [Theory]
    [InlineData(null, null, """{"og":{}}""")]
    [InlineData("--og-type", "article", """{"og":{"type":"article"}}""")]
    public async Task Clear_og_starts_from_no_fields(string? option, string? value, string body)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["og"] = new JsonObject { ["title"] = "A", ["description"] = "B" };
        AnswerLink(cli, current);
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync([.. Arguments(option, value), "--clear-og"]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
    }

    [Fact]
    public async Task Deactivate_switches_the_link_off()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerPatch(cli, link => link["is_active"] = false);

        int exit = await cli.RunAsync("links", "edit", "autumn", "--deactivate");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("""{"is_active":false}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal("· Changed: active.", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task Activate_and_deactivate_exclude_each_other()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "edit", "autumn", "--activate", "--deactivate");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Use either --activate or --deactivate, not both.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_app_rule_goes_on_top_and_the_new_rules_are_shown()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerApps(cli);
        AnswerPatch(cli, link => link["routing_rules"] = new JsonArray(IosRule(), LinkFixtures.DefaultRule()));

        int exit = await cli.RunAsync("links", "edit", "autumn", "--app", "ios:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body!)!.AsObject();
        Assert.Equal(new[] { "routing_rules" }, body.Select(member => member.Key).ToArray());
        JsonArray rules = body["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "app-ios", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal(IosStoreUrl, rules[0]!["then"]!["store_url"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.TargetUrl, rules[1]!["then"]!["url"]!.GetValue<string>());
        Assert.Equal(
            [
                "✓ Link go.example.com/autumn updated, now version 4.",
                "· Changed: routing rules.",
                "",
                "Routing",
                "  1. platform ios → app or store " + IosStoreUrl,
                "  2. everyone else → web " + LinkFixtures.TargetUrl,
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_new_target_with_an_app_moves_the_default_rule_too()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerApps(cli);
        AnswerPatch(cli, _ => { });

        int exit = await cli.RunAsync(
            "links", "edit", "autumn", "--target-url", "https://shop.example.com/new", "--app", "ios:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body!)!;
        Assert.Equal("https://shop.example.com/new", body["target_url"]!.GetValue<string>());
        JsonArray rules = body["routing_rules"]!.AsArray();
        Assert.Equal(new[] { "app-ios", "default" }, rules.Select(rule => rule!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("https://shop.example.com/new", rules[1]!["then"]!["url"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("--title", " Autumn sale ")]
    [InlineData("--tags", "SALE,q4")]
    [InlineData("--activate", null)]
    [InlineData("--starts-at", "2026-11-25T09:00+01:00")]
    [InlineData("--expires-at", "")]
    [InlineData("--template", "")]
    [InlineData("--og-title", "Autumn")]
    [InlineData("--utm-source", "newsletter")]
    public async Task Values_the_link_already_has_are_not_sent(string option, string? value)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, SettledLink());

        int exit = await cli.RunAsync(Arguments(option, value));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Equal(["· Link go.example.com/autumn already has these values, so nothing was saved."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_change_that_changes_nothing_still_prints_the_link_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());

        int exit = await cli.RunAsync("links", "edit", "autumn", "--title", "Autumn sale", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Equal(LinkFixtures.LinkId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Equal(["· Link go.example.com/autumn already has these values, so nothing was saved."], cli.StderrLines);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("--note", "Only a note")]
    public async Task Nothing_to_change_is_refused(string? option, string? value)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(Arguments(option, value));

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Nothing to change. Name at least one option, for example --title.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_quarantined_link_cannot_be_changed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject current = LinkFixtures.LinkObject();
        current["quarantined_at"] = "2026-11-29T10:00:00+00:00";
        AnswerLink(cli, current);

        int exit = await cli.RunAsync("links", "edit", "autumn", "--title", "New title");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            "✗ Link go.example.com/autumn is quarantined, so it cannot be changed.",
            cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_write_conflict_is_tried_again_from_the_link_read_again_with_a_new_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(link =>
        {
            link["version"] = 5;
            link["tags"] = new JsonArray((JsonNode?)"q4");
        }));
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Link(link =>
            {
                link["version"] = 6;
                link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"new");
            })));

        int exit = await cli.RunAsync("links", "edit", "autumn", "--add-tag", "new");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> patches = cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath);
        Assert.Equal(2, patches.Count);
        Assert.Equal("""{"tags":["new"]}""", patches[0].Body);
        Assert.Equal("""{"tags":["q4","new"]}""", patches[1].Body);
        Assert.NotEqual(patches[0].Headers["Idempotency-Key"], patches[1].Headers["Idempotency-Key"]);
        Assert.Equal("✓ Link go.example.com/autumn updated, now version 6.", cli.StdoutLines[0]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_version_jump_after_a_merge_warns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Answer(HttpMethod.Patch, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(link =>
        {
            link["version"] = 6;
            link["tags"] = new JsonArray((JsonNode?)"new");
        }));

        int exit = await cli.RunAsync("links", "edit", "autumn", "--add-tag", "new");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["! The link changed on the server while this command ran (version 3 → 6). Check that nothing was overwritten with `kyberware links versions autumn`."],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_template_is_recorded_by_its_id_and_its_values_are_not_applied()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Answer(HttpMethod.Get, "/api/v1/links/templates", HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        AnswerPatch(cli, link => link["campaign_id"] = LinkFixtures.TemplateId);

        int exit = await cli.RunAsync("links", "edit", "autumn", "--template", "Autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "{\"campaign_id\":\"" + LinkFixtures.TemplateId + "\"}",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath)).Body);
        Assert.Equal(
            [
                "✓ Link go.example.com/autumn updated, now version 4.",
                "· Changed: template.",
                "· The template's values are not applied to an existing link; only its id is recorded.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerPatch(cli, link => link["title"] = "New title");

        int exit = await cli.RunAsync("links", "edit", "autumn", "--title", "New title", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.StdoutLines.Length);
        Assert.StartsWith(LinkFixtures.LinkId + ",go.example.com,autumn,https://go.example.com/autumn,New title,", cli.StdoutLines[1], StringComparison.Ordinal);
        Assert.Empty(cli.StderrLines);
    }

    /// <summary><c>links edit autumn</c> with an option and its value, each left out when <see langword="null"/>.</summary>
    private static string[] Arguments(string? option, string? value)
    {
        List<string> args = ["links", "edit", "autumn"];
        if (option is not null)
        {
            args.Add(option);
        }

        if (value is not null)
        {
            args.Add(value);
        }

        return [.. args];
    }

    /// <summary>Answers the slug search with one link.</summary>
    private static void AnswerLink(CliHarness cli, JsonObject link) =>
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));

    /// <summary>Answers the PATCH with the fixture link at version 4, changed by <paramref name="change"/>.</summary>
    private static void AnswerPatch(CliHarness cli, Action<JsonObject> change) =>
        cli.Answer(HttpMethod.Patch, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(link =>
        {
            link["version"] = 4;
            change(link);
        }));

    /// <summary>Answers the app list with the iOS fixture app.</summary>
    private static void AnswerApps(CliHarness cli) =>
        cli.Answer(HttpMethod.Get, "/api/v1/apps", HttpStatusCode.OK, LinkFixtures.Apps(LinkFixtures.AppObject()));

    /// <summary>The rule <c>--app ios:com.example.shop</c> builds.</summary>
    private static JsonObject IosRule() =>
        new()
        {
            ["id"] = "app-ios",
            ["when"] = new JsonObject { ["platform"] = new JsonArray((JsonNode?)"ios") },
            ["then"] = new JsonObject { ["action"] = "app_or_store", ["store_url"] = IosStoreUrl },
        };

    /// <summary>The fixture link with a start time, an expiry and a template.</summary>
    private static JsonObject ScheduledLink()
    {
        JsonObject link = LinkFixtures.LinkObject();
        link["starts_at"] = "2026-11-25T08:00:00+00:00";
        link["expires_at"] = "2026-12-31T23:00:00+00:00";
        link["campaign_id"] = LinkFixtures.TemplateId;
        return link;
    }

    /// <summary>The fixture link with UTM parameters.</summary>
    private static JsonObject LinkWithUtm()
    {
        JsonObject link = LinkFixtures.LinkObject();
        link["utm"] = new JsonObject { ["utm_source"] = "a", ["utm_medium"] = "b" };
        return link;
    }

    /// <summary>The fixture link with tags, a start time, Open Graph metadata and UTM parameters.</summary>
    private static JsonObject SettledLink()
    {
        JsonObject link = LinkFixtures.LinkObject();
        link["tags"] = new JsonArray((JsonNode?)"q4", (JsonNode?)"sale");
        link["starts_at"] = "2026-11-25T08:00:00+00:00";
        link["og"] = new JsonObject { ["title"] = "Autumn" };
        link["utm"] = new JsonObject { ["utm_source"] = "newsletter" };
        return link;
    }
}
