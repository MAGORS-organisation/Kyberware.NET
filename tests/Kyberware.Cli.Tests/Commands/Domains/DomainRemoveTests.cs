using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainRemoveTests
{
    private const string Question =
        "Type go.example.com to remove domain go.example.com (its app pairings and check history go too; this cannot be undone):";

    private const string LinksHint = "  Delete its links first; `kyberware links list --domain go.example.com --all` shows them.";

    [Fact]
    public async Task Typing_the_host_removes_the_domain()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue(" GO.EXAMPLE.COM ");

        int exit = await cli.RunAsync("domains", "remove", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions);
        CapturedRequest check = Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.LinksPath));
        Assert.Equal(
            "domain_id=" + WorkspaceFixtures.DomainId + "&include_quarantined=true&limit=1",
            LinkTestSupport.Query(check));
        CapturedRequest delete = Assert.Single(Writes(cli));
        Assert.Equal(HttpMethod.Delete, delete.Method);
        Assert.Equal(WorkspaceFixtures.DomainPath(), delete.Uri.AbsolutePath);
        Assert.Null(delete.Body);
        AssertKey(delete);
        Assert.Equal(["✓ Domain go.example.com removed."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_domain_with_links_exits_5_before_asking()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli, LinkFixtures.LinkObject());
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(Writes(cli));
        Assert.Equal(["✗ go.example.com still has links, so it cannot be removed.", LinksHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_links_skips_the_check()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.LinksPath);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(Writes(cli));
        Assert.Contains("Could not check the links of go.example.com; the server decides.", cli.StderrLines);
        Assert.Equal(["✓ Domain go.example.com removed."], cli.StdoutLines);
    }

    [Fact]
    public async Task Without_verbose_a_skipped_check_says_nothing()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.LinksPath);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Another_answer_keeps_the_domain()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue("links.example.org");

        int exit = await cli.RunAsync("domains", "remove", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(["· Domain go.example.com was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_kept_domain_is_reported_as_not_removed_for_scripts()
    {
        using CliHarness cli = await SignedInAsync(true, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(
            "{\"id\":\"" + WorkspaceFixtures.DomainId + "\",\"host\":\"go.example.com\",\"removed\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Domain go.example.com was kept."], cli.StderrLines);
    }

    [Fact]
    public async Task Yes_removes_without_asking_and_reports_it_for_scripts()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(Writes(cli));
        Assert.Equal(
            "{\"id\":\"" + WorkspaceFixtures.DomainId + "\",\"host\":\"go.example.com\",\"removed\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["✓ Domain go.example.com removed."], cli.StderrLines);
    }

    [Fact]
    public async Task Csv_is_one_row_of_id_host_and_removed()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["id,host,removed", WorkspaceFixtures.DomainId + ",go.example.com,true"], cli.StdoutLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(Writes(cli));
        Assert.Equal(
            [
                "✗ Removing domain go.example.com needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to remove it without asking.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Removing_the_default_domain_names_the_next_one_to_choose()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        AnswerLinks(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Domain go.example.com removed.",
                "· go.example.com was the default domain. Choose another: `kyberware domains edit links.example.org --default`",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Removing_another_domain_does_not_mention_the_default()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));
        AnswerLinks(cli);
        AnswerDeleted(cli, WorkspaceFixtures.OtherDomainId);

        int exit = await cli.RunAsync("domains", "remove", WorkspaceFixtures.OtherDomainId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ Domain links.example.org removed."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_refusal_because_of_links_names_this_host()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        cli.AnswerWith(
            HttpMethod.Delete,
            WorkspaceFixtures.DomainPath(),
            _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "domain-in-use", "Delete or move the links first."));

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(["✗ The domain still serves links, so it cannot be removed.", LinksHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_remove_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        AnswerLinks(cli);
        Forbid(cli, HttpMethod.Delete, WorkspaceFixtures.DomainPath());

        int exit = await cli.RunAsync("domains", "remove", "go.example.com", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ChangeDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered DELETE /api/v1/domains/" + WorkspaceFixtures.DomainId
                + " with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "remove", "go.example.com");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ChangeDomainsMessage, WhoamiHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(Writes(cli));
    }

    /// <summary>Answers the links check with a page of the links.</summary>
    private static void AnswerLinks(CliHarness cli, params JsonObject[] links) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(links));

    /// <summary>Answers the delete of the fixture domain with 204.</summary>
    private static void AnswerDeleted(CliHarness cli, string id = WorkspaceFixtures.DomainId) =>
        cli.Answer(HttpMethod.Delete, WorkspaceFixtures.DomainPath(id), HttpStatusCode.NoContent, string.Empty);
}
