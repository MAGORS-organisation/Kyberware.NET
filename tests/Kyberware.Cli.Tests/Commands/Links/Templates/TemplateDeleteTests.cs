using System.Net;
using System.Text.Json;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Templates;

public sealed class TemplateDeleteTests
{
    private const string Question =
        "Type Autumn to delete template " + LinkFixtures.TemplateId + " (links created from it keep their values; this cannot be undone):";

    [Fact]
    public async Task Typing_the_name_deletes_the_template()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);
        cli.Prompt.Answers.Enqueue("  autumn ");

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { Question }, cli.Prompt.Questions);
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
        TemplateTestData.AssertIdempotencyKey(delete);
        Assert.Null(delete.Body);
        Assert.Equal(["✓ Template \"Autumn\" deleted."], cli.StdoutLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_name_finds_the_template_to_delete()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        cli.Answer(HttpMethod.Delete, TemplateTestData.TemplatePath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("links", "templates", "delete", "Autumn", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Another_answer_keeps_the_template()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);
        cli.Prompt.Answers.Enqueue("winter");

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
        Assert.Equal(["· Template \"Autumn\" was kept."], cli.StdoutLines);
    }

    [Theory]
    [InlineData("Spring\tsale")]
    [InlineData("Bell\u0007")]
    [InlineData("Esc\u001b[2J")]
    [InlineData("Sale :fire: 2026")]
    [InlineData("Wide\u00a0space")]
    [InlineData("Hidden\u200bspace")]
    public async Task A_name_that_cannot_be_typed_as_shown_is_confirmed_with_the_id(string name)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli, name);
        cli.Prompt.Answers.Enqueue(" " + LinkFixtures.TemplateId.ToUpperInvariant() + " ");

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "Type " + LinkFixtures.TemplateId + " to delete template \"" + name
                    + "\", whose name cannot be typed (links created from it keep their values; this cannot be undone):",
            },
            cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task A_name_that_cannot_be_typed_is_kept_when_the_answer_is_the_name_as_shown()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli, "Spring\tsale");
        cli.Prompt.Answers.Enqueue("Spring sale");

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
        Assert.Equal(["· Template \"Spring sale\" was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_name_with_plain_colons_is_still_typed()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli, "Q4: launch a:b:c");
        cli.Prompt.Answers.Enqueue("q4: launch a:b:c");

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[] { "Type Q4: launch a:b:c to delete template " + LinkFixtures.TemplateId + " (links created from it keep their values; this cannot be undone):" },
            cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Yes_deletes_without_asking()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_deleted()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId);

        Assert.Equal(ExitCodes.Usage, exit);
        string[] expected =
        [
            "✗ Deleting template \"Autumn\" needs a confirmation, and there is no terminal to ask in.",
            "  Add --yes to delete it without asking.",
        ];
        Assert.Equal(expected, cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task Json_reports_the_deleted_template()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AssertResult(cli.Stdout, deleted: true);
        Assert.Equal(["✓ Template \"Autumn\" deleted."], cli.StderrLines);
    }

    [Fact]
    public async Task Json_after_a_declined_confirmation_reports_that_nothing_was_deleted()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerTemplate(cli);
        cli.Prompt.Answers.Enqueue(string.Empty);

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AssertResult(cli.Stdout, deleted: false);
        Assert.Equal(["· Template \"Autumn\" was kept."], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, TemplateTestData.TemplatePath));
    }

    [Fact]
    public async Task A_template_deleted_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());
        cli.AnswerWith(
            HttpMethod.Delete,
            TemplateTestData.TemplatePath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found", "There is no template with that identifier."));

        int exit = await cli.RunAsync("links", "templates", "delete", LinkFixtures.TemplateId, "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    private static void AnswerTemplate(CliHarness cli, string name = "Autumn")
    {
        cli.Answer(HttpMethod.Get, TemplateTestData.TemplatePath, HttpStatusCode.OK, LinkFixtures.TemplateObject(name).ToJsonString());
        cli.Answer(HttpMethod.Delete, TemplateTestData.TemplatePath, HttpStatusCode.NoContent, string.Empty);
    }

    private static void AssertResult(string stdout, bool deleted)
    {
        using JsonDocument document = JsonDocument.Parse(stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(LinkFixtures.TemplateId, root.GetProperty("id").GetString());
        Assert.Equal("Autumn", root.GetProperty("name").GetString());
        Assert.Equal(deleted, root.GetProperty("deleted").GetBoolean());
        Assert.Equal(3, root.EnumerateObject().Count());
    }
}
