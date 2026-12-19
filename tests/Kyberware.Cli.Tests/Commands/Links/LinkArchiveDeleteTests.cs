using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links;

public sealed class LinkArchiveDeleteTests
{
    private const string LinksPath = "/api/v1/links";

    private const string ArchivePath = LinkFixtures.LinkPath + "/archive";

    private const string Question =
        "Type autumn to delete go.example.com/autumn and its history (its slug becomes free again; this cannot be undone):";

    [Fact]
    public async Task Archive_is_a_bodiless_post_with_a_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Answer(HttpMethod.Post, ArchivePath, HttpStatusCode.OK, Archived());

        int exit = await cli.RunAsync("links", "archive", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest archive = Assert.Single(cli.RequestsTo(HttpMethod.Post, ArchivePath));
        Assert.Null(archive.Body);
        Assert.True(Guid.TryParseExact(archive.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(
            [
                "✓ Link go.example.com/autumn archived. It now answers 404.",
                "· Switch it back on with `kyberware links edit autumn --activate`.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Archive_prints_the_archived_link_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Answer(HttpMethod.Post, ArchivePath, HttpStatusCode.OK, Archived());

        int exit = await cli.RunAsync("links", "archive", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode link = JsonNode.Parse(cli.Stdout)!;
        Assert.False(link["is_active"]!.GetValue<bool>());
        Assert.Equal(4, link["version"]!.GetValue<int>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task An_archived_link_is_left_alone()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject archived = LinkFixtures.LinkObject();
        archived["is_active"] = false;
        AnswerLink(cli, archived);

        int exit = await cli.RunAsync("links", "archive", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ArchivePath));
        Assert.Equal(["· Link go.example.com/autumn is already archived."], cli.StdoutLines);
    }

    [Fact]
    public async Task An_archived_link_is_still_printed_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject archived = LinkFixtures.LinkObject();
        archived["is_active"] = false;
        AnswerLink(cli, archived);

        int exit = await cli.RunAsync("links", "archive", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ArchivePath));
        Assert.Equal(LinkFixtures.LinkId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Equal(["· Link go.example.com/autumn is already archived."], cli.StderrLines);
    }

    [Fact]
    public async Task A_quarantined_link_cannot_be_archived()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, Quarantined());

        int exit = await cli.RunAsync("links", "archive", "autumn");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            "✗ Link go.example.com/autumn is quarantined, so it cannot be changed.",
            cli.StderrLines[0]);
        Assert.Equal(
            "  A link is quarantined after an abuse report or a failed safety check, and only the instance operator can "
                + "release it; `kyberware abuse reports` shows the reports against your links.",
            cli.StderrLines[1]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Post, ArchivePath));
    }

    [Fact]
    public async Task Typing_the_slug_deletes_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue(" AUTUMN ");

        int exit = await cli.RunAsync("links", "delete", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { Question }, cli.Prompt.Questions);
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
        Assert.Null(delete.Body);
        Assert.True(Guid.TryParseExact(delete.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(["✓ Link go.example.com/autumn deleted."], cli.StdoutLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Another_answer_keeps_the_link()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue("winter");

        int exit = await cli.RunAsync("links", "delete", "autumn");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
        Assert.Equal(["· Link go.example.com/autumn was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_kept_link_is_reported_as_not_deleted_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("links", "delete", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
        JsonNode result = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(LinkFixtures.LinkId, result["id"]!.GetValue<string>());
        Assert.Equal(LinkFixtures.ShortUrl, result["short_url"]!.GetValue<string>());
        Assert.False(result["deleted"]!.GetValue<bool>());
        Assert.Equal(["· Link go.example.com/autumn was kept."], cli.StderrLines);
    }

    [Fact]
    public async Task Yes_deletes_without_asking_and_reports_it_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("links", "delete", "autumn", "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
        Assert.Equal(
            "{\"id\":\"" + LinkFixtures.LinkId + "\",\"short_url\":\"" + LinkFixtures.ShortUrl + "\",\"deleted\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());

        int exit = await cli.RunAsync("links", "delete", "autumn");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Deleting link go.example.com/autumn needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to delete it without asking.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_write_conflict_suggests_archiving_and_is_not_retried()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerLink(cli, LinkFixtures.LinkObject());
        cli.AnswerWith(HttpMethod.Delete, LinkFixtures.LinkPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"));

        int exit = await cli.RunAsync("links", "delete", "autumn", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
        Assert.StartsWith(
            "✗ The object changed while the request was being processed, or its current state does not allow this change.",
            cli.StderrLines[0],
            StringComparison.Ordinal);
        Assert.Equal(
            "  A link with an abuse report that is not closed (rejected or resolved) cannot be deleted; "
                + "`kyberware abuse reports` shows it. Archive the link instead: `kyberware links archive autumn`.",
            cli.StderrLines[^1]);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_quarantined_link_cannot_be_deleted_and_nothing_is_asked()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerLink(cli, Quarantined());

        int exit = await cli.RunAsync("links", "delete", "autumn");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, LinkFixtures.LinkPath));
    }

    /// <summary>Answers the slug search with one link.</summary>
    private static void AnswerLink(CliHarness cli, JsonObject link) =>
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));

    /// <summary>Answers the delete with 204.</summary>
    private static void AnswerDeleted(CliHarness cli) =>
        cli.Answer(HttpMethod.Delete, LinkFixtures.LinkPath, HttpStatusCode.NoContent, string.Empty);

    /// <summary>The fixture link as the archive answers it: switched off, version 4.</summary>
    private static string Archived() =>
        LinkFixtures.Link(link =>
        {
            link["is_active"] = false;
            link["version"] = 4;
        });

    /// <summary>The fixture link, quarantined after an abuse report.</summary>
    private static JsonObject Quarantined()
    {
        JsonObject link = LinkFixtures.LinkObject();
        link["quarantined_at"] = "2026-11-29T10:00:00+00:00";
        return link;
    }
}
