using Kyberware.Cli.Commands.Links;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands;

public sealed class LinksModuleTests
{
    [Fact]
    public void Every_value_that_may_be_a_dash_warns_about_windows_powershell_in_its_help()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext("links").Parse.RootCommandResult.Command;

        string?[] descriptions =
        [
            Find(root, "links", "import").Arguments.Single(argument => argument.Name == "file").Description,
            OptionOf(Find(root, "links", "import"), "--resume").Description,
            OptionOf(Find(root, "links", "create"), "--rules-file").Description,
            OptionOf(Find(root, "links", "rules", "edit"), "--file").Description,
            OptionOf(Find(root, "links", "templates", "create"), "--rules-file").Description,
            OptionOf(Find(root, "links", "templates", "edit"), "--rules-file").Description,
        ];

        Assert.All(descriptions, description =>
        {
            Assert.NotNull(description);
            Assert.Contains("- reads", description, StringComparison.Ordinal);
            Assert.Contains(LocalFiles.StandardStreamHelp, description, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_qr_file_option_warns_about_powershell_before_7_4()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext("links").Parse.RootCommandResult.Command;

        string? description = OptionOf(Find(root, "links", "qr"), "--file").Description;

        Assert.Equal(
            "Where to save the image; - writes it to standard output. Default: <slug>.<format> in the current directory. "
                + "In PowerShell before 7.4, > damages binary output, so use -o <file>.",
            description);
    }

    [Fact]
    public void The_qr_size_option_names_its_default_and_says_that_a_png_can_be_smaller()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext("links").Parse.RootCommandResult.Command;

        Assert.Equal(
            "The size of the image in pixels, from 64 to 2048. Default: 512. "
                + "A PNG can be smaller, because each square of the code has the same whole number of pixels.",
            OptionOf(Find(root, "links", "qr"), "--size").Description);
    }

    /// <summary>A new link or template has no value that an empty text can remove.</summary>
    [Theory]
    [InlineData("links create", "")]
    [InlineData("links templates create", "")]
    [InlineData(
        "links edit",
        "--title --description --deeplink-path --og-title --og-description --og-image --og-site-name --og-type --og-twitter-card "
            + "--starts-at --expires-at --expired-url")]
    [InlineData(
        "links templates edit",
        "--target-url --deeplink-path --og-title --og-description --og-image --og-site-name --og-type --og-twitter-card")]
    public void Only_the_options_of_edit_say_that_an_empty_value_removes_the_old_one(string path, string removable)
    {
        using CliHarness cli = new();
        Command command = Find(cli.CreateContext("links").Parse.RootCommandResult.Command, path.Split(' '));

        Assert.DoesNotContain(command.Options, option => option.Description!.Contains("With edit", StringComparison.Ordinal));
        Assert.Equal(
            removable,
            string.Join(' ', command.Options.Where(option => option.Description!.EndsWith(" \"\" removes it.", StringComparison.Ordinal)).Select(option => option.Name)));
    }

    [Fact]
    public async Task Help_lists_the_links_command()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(cli.StdoutLines, line => line.TrimStart().StartsWith("links ", StringComparison.Ordinal));
        Assert.Contains("Create, change and test short links", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_links_command_has_its_own_help()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("links", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("Create, change and test short links and their routing rules.", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("links", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeatable_options_take_one_value_per_token_and_keep_commas_for_the_parser()
    {
        Option<string[]> tag = LinkOptionFactory.Tag();
        RootCommand root = new() { tag };

        ParseResult parse = root.Parse(["--tag", "q4", "--tag", "sale,black friday"]);

        Assert.Empty(parse.Errors);
        Assert.Equal(new[] { "q4", "sale,black friday" }, parse.GetValue(tag));
    }

    [Fact]
    public void A_repeatable_option_given_twice_in_one_token_is_refused()
    {
        Option<string[]> tag = LinkOptionFactory.Tag();
        RootCommand root = new() { tag };

        ParseResult parse = root.Parse(["--tag", "q4", "sale"]);

        Assert.NotEmpty(parse.Errors);
    }

    [Fact]
    public void A_text_option_keeps_an_empty_value_apart_from_an_absent_one()
    {
        Option<string?> title = LinkOptionFactory.Title();
        Option<string?> note = LinkOptionFactory.Note();
        RootCommand root = new() { title, note };

        ParseResult parse = root.Parse(["--title", ""]);

        Assert.Empty(parse.Errors);
        Assert.Equal(string.Empty, parse.GetValue(title));
        Assert.Null(parse.GetValue(note));
    }

    [Fact]
    public void The_link_argument_is_required_unless_optional()
    {
        RootCommand required = new() { LinkOptionFactory.LinkArgument() };
        Argument<string?> optionalArgument = LinkOptionFactory.LinkArgument(optional: true);
        RootCommand optional = new() { optionalArgument };

        Assert.NotEmpty(required.Parse([]).Errors);
        ParseResult parse = optional.Parse([]);
        Assert.Empty(parse.Errors);
        Assert.Null(parse.GetValue(optionalArgument));
        Assert.Equal(LinkOptionFactory.LinkDescription, optionalArgument.Description);
    }

    [Fact]
    public void Every_factory_builds_a_new_option_with_its_name()
    {
        Option[] options =
        [
            LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription), LinkOptionFactory.Title(), LinkOptionFactory.Description(),
            LinkOptionFactory.TargetUrl(), LinkOptionFactory.DeeplinkPath(), LinkOptionFactory.Tag(), LinkOptionFactory.Tags(),
            LinkOptionFactory.AddTag(), LinkOptionFactory.RemoveTag(), LinkOptionFactory.Utm(), LinkOptionFactory.UtmSource(),
            LinkOptionFactory.UtmMedium(), LinkOptionFactory.UtmCampaign(), LinkOptionFactory.RemoveUtm(), LinkOptionFactory.ClearUtm(),
            LinkOptionFactory.OgTitle(), LinkOptionFactory.OgDescription(), LinkOptionFactory.OgImage(), LinkOptionFactory.OgSiteName(),
            LinkOptionFactory.OgType(), LinkOptionFactory.OgTwitterCard(), LinkOptionFactory.ClearOg(), LinkOptionFactory.Template(),
            LinkOptionFactory.StartsAt(), LinkOptionFactory.ExpiresAt(), LinkOptionFactory.ExpiredUrl(), LinkOptionFactory.App(),
            LinkOptionFactory.RulesFile(), LinkOptionFactory.Note(),
        ];

        string[] expected =
        [
            "--domain", "--title", "--description", "--target-url", "--deeplink-path", "--tag", "--tags", "--add-tag", "--remove-tag",
            "--utm", "--utm-source", "--utm-medium", "--utm-campaign", "--remove-utm", "--clear-utm", "--og-title", "--og-description",
            "--og-image", "--og-site-name", "--og-type", "--og-twitter-card", "--clear-og", "--template", "--starts-at", "--expires-at",
            "--expired-url", "--app", "--rules-file", "--note",
        ];
        Assert.Equal(expected, options.Select(option => option.Name));
        Assert.All(options, option => Assert.False(string.IsNullOrWhiteSpace(option.Description)));
        Assert.NotSame(LinkOptionFactory.Tag(), LinkOptionFactory.Tag());
    }

    private static Command Find(Command root, params string[] path)
    {
        Command command = root;
        foreach (string name in path)
        {
            command = command.Subcommands.Single(subcommand => subcommand.Name == name);
        }

        return command;
    }

    private static Option OptionOf(Command command, string name) =>
        command.Options.Single(option => option.Name == name);
}
