using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Output;

namespace Kyberware.Cli.Tests;

public sealed class CliApplicationTests
{
    /// <summary>The root commands in the order of the approved design tree (part 7 index §1.1).</summary>
    private static readonly string[] RootOrder =
    [
        "login", "logout", "whoami", "profile", "status", "setup", "links", "domains", "apps",
        "webhooks", "stats", "watch", "abuse", "keys",
        "workspace", "workspaces", "privacy", "export", "completion",
    ];

    /// <summary>The help texts of the nine part 7 groups and commands (part 7 index §1.2), word for word.</summary>
    private static readonly (string Name, string Description)[] PartSevenDescriptions =
    [
        ("webhooks", "Send the events of your workspace to your own HTTPS endpoints, and check their deliveries."),
        ("stats", "Show the clicks, installs and conversions of the workspace."),
        ("watch", "Follow clicks, installs, webhook deliveries and abuse reports live until you press q."),
        ("abuse", "Read the abuse reports against your links. The instance operator also decides them and quarantines links."),
        ("workspace", "Show and change the workspace you are signed in to."),
        ("workspaces", "Manage every workspace on the server. Instance operator only."),
        ("privacy", "Handle data protection requests about the people who installed your apps."),
        ("export", "Download the workspace's settings, links, installs, attributions, abuse reports and audit log as one ZIP file."),
        ("completion", "Print the script that completes kyberware commands in your shell."),
    ];

    [Fact]
    public async Task Root_without_arguments_prints_the_header_usage_first_steps_and_help_hint()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal($"Kyberware CLI {CliApplication.ProductVersion}", lines[0]);
        Assert.Equal(string.Empty, lines[1]);
        Assert.StartsWith("Usage: kyberware", lines[2], StringComparison.Ordinal);
        int login = Array.FindIndex(lines, line => line.TrimStart().StartsWith("kyberware login", StringComparison.Ordinal));
        int setup = Array.FindIndex(lines, line => line.TrimStart().StartsWith("kyberware setup", StringComparison.Ordinal));
        int status = Array.FindIndex(lines, line => line.TrimStart().StartsWith("kyberware status", StringComparison.Ordinal));
        Assert.True(login > 2, "The first steps do not name `kyberware login`.");
        Assert.True(setup > login, "The first steps do not name `kyberware setup` after `kyberware login`.");
        Assert.True(status > setup, "The first steps do not name `kyberware status` after `kyberware setup`.");
        Assert.Contains("kyberware --help", lines[^1], StringComparison.Ordinal);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_header_has_no_subtitle()
    {
        using CliHarness cli = new();

        await cli.RunAsync();

        Assert.Equal($"Kyberware CLI {CliApplication.ProductVersion}", cli.StdoutLines[0]);
    }

    [Fact]
    public async Task Version_option_prints_only_the_product_version()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("--version");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(CliApplication.ProductVersion + Environment.NewLine, cli.Stdout);
        Assert.DoesNotContain("+", cli.Stdout, StringComparison.Ordinal);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public void Product_version_has_no_build_metadata()
    {
        Assert.DoesNotContain('+', CliApplication.ProductVersion);
        Assert.StartsWith("1.0.0", CliApplication.ProductVersion, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_lists_the_commands_and_the_global_options()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("--help");

        Assert.Equal(ExitCodes.Success, exit);
        foreach (string expected in new[] { "login", "logout", "whoami", "profile", "--profile", "--server", "--output", "--json", "--no-color", "--verbose", "--yes" })
        {
            Assert.Contains(expected, cli.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_root_lists_its_commands_in_help_order()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Assert.Equal(RootOrder, root.Subcommands.Select(command => command.Name).ToArray());
    }

    [Fact]
    public async Task Help_lists_every_command_in_the_order_of_the_design_tree()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("--help");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        int previous = Array.FindIndex(lines, line => line.StartsWith("Commands:", StringComparison.Ordinal));
        Assert.True(previous >= 0, "Help has no command section.");
        foreach (string name in RootOrder)
        {
            int line = Array.FindIndex(
                lines,
                previous + 1,
                candidate => candidate.TrimStart().StartsWith(name + " ", StringComparison.Ordinal));
            Assert.True(line > previous, "Help does not list `" + name + "` after the commands before it.");
            previous = line;
        }
    }

    [Fact]
    public void The_part_seven_modules_are_registered_with_their_descriptions()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Dictionary<string, string?> descriptions = root.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);

        foreach ((string name, string description) in PartSevenDescriptions)
        {
            Assert.Equal(description, descriptions.GetValueOrDefault(name));
        }
    }

    [Fact]
    public void The_part_seven_module_descriptions_are_the_texts_of_the_spec()
    {
        string[] descriptions =
        [
            Kyberware.Cli.Commands.Webhooks.WebhooksModule.Description,
            Kyberware.Cli.Commands.Stats.StatsModule.Description,
            Kyberware.Cli.Commands.Watch.WatchModule.Description,
            Kyberware.Cli.Commands.Abuse.AbuseModule.Description,
            Kyberware.Cli.Commands.Workspaces.WorkspaceModule.Description,
            Kyberware.Cli.Commands.Workspaces.WorkspacesModule.Description,
            Kyberware.Cli.Commands.Privacy.PrivacyModule.Description,
            Kyberware.Cli.Commands.Export.ExportModule.Description,
            Kyberware.Cli.Commands.Completion.CompletionModule.Description,
        ];

        Assert.Equal(PartSevenDescriptions.Select(entry => entry.Description).ToArray(), descriptions);
    }

    [Theory]
    [InlineData("watch")]
    [InlineData("export")]
    public void Watch_and_export_are_commands_without_subcommands(string name)
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Command command = root.Subcommands.Single(candidate => candidate.Name == name);

        Assert.Empty(command.Subcommands);
    }

    [Fact]
    public void Completion_is_registered_last_so_it_sees_every_other_command()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Assert.Equal("completion", root.Subcommands.Last().Name);
    }

    [Fact]
    public async Task The_first_steps_name_login_without_a_kind_of_credential()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("  kyberware login    Sign in to a Kyberware server.", cli.StdoutLines);
        Assert.DoesNotContain("API key", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void The_verbose_option_says_that_no_credential_is_shown()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Option verbose = root.Options.Single(option => option.Name == "--verbose");

        Assert.Equal("Show every request and its status on standard error. Credentials are never shown.", verbose.Description);
    }

    [Fact]
    public void The_new_commands_carry_the_descriptions_of_the_spec()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        Dictionary<string, string?> descriptions = root.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);

        Assert.Equal(
            "Check the server and the workspace you are signed in to: what is left to set up and what needs attention.",
            descriptions["status"]);
        Assert.Equal("Set up your workspace step by step: domain, DNS check, app, first link and SDK key.", descriptions["setup"]);
        Assert.Equal("Manage the domains of your short links, their DNS check and app association files.", descriptions["domains"]);
        Assert.Equal("Register the mobile apps your links open, and their SDK keys.", descriptions["apps"]);
        Assert.Equal("Manage the API keys of the workspace.", descriptions["keys"]);
    }

    [Fact]
    public void The_module_descriptions_are_the_texts_of_the_spec()
    {
        Assert.Equal(
            "Check the server and the workspace you are signed in to: what is left to set up and what needs attention.",
            Kyberware.Cli.Commands.Status.StatusModule.Description);
        Assert.Equal(
            "Set up your workspace step by step: domain, DNS check, app, first link and SDK key.",
            Kyberware.Cli.Commands.Setup.SetupModule.Description);
        Assert.Equal(
            "Manage the domains of your short links, their DNS check and app association files.",
            Kyberware.Cli.Commands.Domains.DomainsModule.Description);
        Assert.Equal("Register the mobile apps your links open, and their SDK keys.", Kyberware.Cli.Commands.Apps.AppsModule.Description);
        Assert.Equal("Manage the API keys of the workspace.", Kyberware.Cli.Commands.Keys.KeysModule.Description);
    }

    [Fact]
    public async Task An_unknown_command_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("frobnicate");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Stdout);
        Assert.StartsWith("✗ ", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("frobnicate", cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("kyberware --help", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_group_without_a_subcommand_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("profile");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("kyberware profile --help", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_output_format_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("profile", "list", "--output", "xml");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("table, json, yaml or csv", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("xml", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parse_error_never_repeats_a_key()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("whoami", CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("[redacted]", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("@", "")]
    [InlineData("", CliHarness.ApiKey)]
    [InlineData("my_", "")]
    [InlineData("", "_old")]
    public async Task A_parse_error_never_repeats_a_key_inside_a_longer_token(string before, string after)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("whoami", before + CliHarness.ApiKey + after);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("[redacted]", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Response file", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_at_sign_before_a_key_does_not_read_a_response_file()
    {
        using CliHarness cli = new();
        cli.StandardInput = CliHarness.ApiKey;

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--with-token", "@" + CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("does not take the API key as an argument", cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Response file", cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_terminal_without_NO_COLOR_gets_styled_output()
    {
        using CliHarness cli = new() { Interactive = true, NoColor = false };
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("profile", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(OutputSamples.Esc, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_color_flag_turns_styles_off_on_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true, NoColor = false };
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("profile", "list", "--no-color");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(OutputSamples.Esc, cli.Stdout + cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("Name", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NO_COLOR_turns_styles_off_on_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true, NoColor = true };
        await cli.SeedProfileAsync(ProfileNames.Default);

        int exit = await cli.RunAsync("profile", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain(OutputSamples.Esc, cli.Stdout + cli.Stderr, StringComparison.Ordinal);
        Assert.Contains("Name", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--json", "profile", "list")]
    [InlineData("profile", "list", "--json")]
    [InlineData("profile", "--output", "json", "list")]
    public async Task Global_options_apply_wherever_they_stand(params string[] args)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(args);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("[]", cli.Stdout.Trim());
    }
}
