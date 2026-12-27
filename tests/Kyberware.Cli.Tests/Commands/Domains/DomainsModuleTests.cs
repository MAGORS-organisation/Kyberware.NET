using Kyberware.Cli.Commands.Domains;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainsModuleTests
{
    [Fact]
    public void The_domains_group_lists_its_commands_in_help_order()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext("domains").Parse.RootCommandResult.Command;

        Command domains = root.Subcommands.Single(command => command.Name == "domains");

        Assert.Equal(DomainsModule.Description, domains.Description);
        Assert.Equal(
            ["list", "get", "add", "edit", "remove", "verify", "history"],
            domains.Subcommands.Select(command => command.Name).ToArray());
    }

    [Theory]
    [InlineData("list", "List the domains of the workspace.")]
    [InlineData("get", "Show one domain: its status, DNS record and last checks.")]
    [InlineData("add", "Add a domain for short links. Shows the DNS record to publish when the server asks for one.")]
    [InlineData("edit", "Change a domain. Only the options you give change.")]
    [InlineData("remove", "Remove a domain that has no links, with its check history. Asks you to type its host unless --yes is given.")]
    [InlineData("history", "Show the recent checks of a domain, newest first.")]
    public void Every_command_has_its_help_text(string name, string description)
    {
        using CliHarness cli = new();

        Assert.Equal(description, Find(cli, name).Description);
    }

    [Fact]
    public void The_verify_help_says_where_the_association_files_are()
    {
        using CliHarness cli = new();

        string? description = Find(cli, "verify").Description;

        Assert.NotNull(description);
        Assert.StartsWith(
            "Check the DNS ownership record, HTTPS and the app association files of a domain. ",
            description,
            StringComparison.Ordinal);
        Assert.EndsWith(
            "Apple file is /.well-known/apple-app-site-association and Android file is /.well-known/assetlinks.json on the domain.",
            description,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_limit_of_the_history_has_its_help_text()
    {
        using CliHarness cli = new();

        Option limit = Assert.Single(Find(cli, "history").Options);

        Assert.Equal("--limit", limit.Name);
        Assert.Equal("How many results to read, from 1 to 5000. Default: 200.", limit.Description);
    }

    [Fact]
    public void The_open_graph_options_of_edit_say_that_they_replace_all_six_values()
    {
        using CliHarness cli = new();

        Command edit = Find(cli, "edit");
        Command add = Find(cli, "add");

        string[] names = ["--og-title", "--og-description", "--og-image", "--og-site-name", "--og-type", "--og-twitter-card"];
        Assert.All(names, name =>
        {
            Assert.Equal(
                "Default Open Graph value for links on this domain that set none. Replaces all six default values; "
                    + "those you do not name become empty.",
                edit.Options.Single(option => option.Name == name).Description);
            Assert.Equal(
                "Default Open Graph value for links on this domain that set none.",
                add.Options.Single(option => option.Name == name).Description);
        });
        Assert.Contains(edit.Options, option => option.Name == "--clear-og");
        Assert.DoesNotContain(add.Options, option => option.Name == "--clear-og");
    }

    [Theory]
    [InlineData(null, false, null)]
    [InlineData("off", false, "off")]
    [InlineData(" Aggregate_Only ", false, "aggregate_only")]
    [InlineData("FULL", true, "full")]
    [InlineData("inherit", true, "")]
    [InlineData("", true, "")]
    public void A_consent_mode_is_read_in_lower_case(string? text, bool allowInherit, string? expected)
    {
        Assert.Equal(expected, DomainOptions.ParseConsentMode(text, allowInherit));
    }

    [Theory]
    [InlineData("inherit", false, "--consent-mode must be off, aggregate_only or full.")]
    [InlineData("", false, "--consent-mode must be off, aggregate_only or full.")]
    [InlineData("strict", true, "--consent-mode must be off, aggregate_only, full or inherit.")]
    public void Another_consent_mode_is_refused(string text, bool allowInherit, string message)
    {
        CliException ex = Assert.Throws<CliException>(() => DomainOptions.ParseConsentMode(text, allowInherit));

        Assert.Equal(message, ex.Message);
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    /// <summary>The <c>domains</c> subcommand with a name.</summary>
    private static Command Find(CliHarness cli, string name) =>
        cli.CreateContext("domains")
            .Parse.RootCommandResult.Command.Subcommands.Single(command => command.Name == "domains")
            .Subcommands.Single(command => command.Name == name);
}
