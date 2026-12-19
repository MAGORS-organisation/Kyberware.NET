using System.CommandLine.Completions;

using Kyberware.Cli.Commands.Export;
using Kyberware.Cli.Commands.Workspaces;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspaceModulesTests
{
    [Fact]
    public void The_workspace_group_holds_show_and_edit_with_the_texts_of_the_spec()
    {
        using CliHarness cli = new();
        Command workspace = Find(cli, "workspace");

        Assert.Equal("Show and change the workspace you are signed in to.", workspace.Description);
        Assert.Equal(["show", "edit"], workspace.Subcommands.Select(command => command.Name).ToArray());
        Assert.Equal("Show the workspace: its name, slug, status and consent mode.", Find(cli, "workspace", "show").Description);
        Assert.Equal(
            "Change the name or consent mode of the workspace. The server allows this only to the instance operator.",
            Find(cli, "workspace", "edit").Description);
    }

    [Fact]
    public void The_workspaces_group_holds_list_create_edit_and_delete_with_the_texts_of_the_spec()
    {
        using CliHarness cli = new();
        Command workspaces = Find(cli, "workspaces");

        Assert.Equal("Manage every workspace on the server. Instance operator only.", workspaces.Description);
        Assert.Equal(["list", "create", "edit", "delete"], workspaces.Subcommands.Select(command => command.Name).ToArray());
        Assert.Equal("List the workspaces of the server.", Find(cli, "workspaces", "list").Description);
        Assert.Equal("Create a workspace.", Find(cli, "workspaces", "create").Description);
        Assert.Equal(
            "Change the name, consent mode or status of a workspace. Only the options you give change.",
            Find(cli, "workspaces", "edit").Description);
        Assert.Equal(
            "Delete a workspace for good: it stops working and its data stays for the audit trail. Asks you to type its slug unless"
                + " --yes is given.",
            Find(cli, "workspaces", "delete").Description);
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("workspaces")]
    public async Task A_group_alone_is_a_usage_error(string group)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(group);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public void Export_is_a_command_without_subcommands_with_its_file_options()
    {
        using CliHarness cli = new();
        Command export = Find(cli, "export");

        Assert.Equal(
            "Download the workspace's settings, links, installs, attributions, abuse reports and audit log as one ZIP file.",
            export.Description);
        Assert.Empty(export.Subcommands);
        Option file = export.Options.Single(option => option.Name == "--file");
        Assert.Contains("-o", file.Aliases);
        Assert.Equal(
            "Where to save the archive: a file, or a directory to save it in under the server's file name. - writes it to standard"
                + " output without checking it. Default: the server's file name in the current directory. In PowerShell, pipes and > can"
                + " change non-ASCII and binary data; pass a file name instead.",
            file.Description);
        Assert.Equal("Replace the file when it exists.", export.Options.Single(option => option.Name == "--force").Description);
        Assert.Equal(TimeSpan.FromMinutes(2), ExportCommand.IdleTimeout);
    }

    [Fact]
    public void The_arguments_and_options_carry_their_help_texts()
    {
        using CliHarness cli = new();

        Assert.Equal(
            "The workspace: its slug, its id or the last 8 characters of its id.",
            Find(cli, "workspaces", "edit").Arguments.Single().Description);
        Assert.Equal(WorkspaceArgument.Description, Find(cli, "workspaces", "delete").Arguments.Single().Description);
        Assert.Equal(
            "The slug of the new workspace: 3 to 64 lower-case letters, digits, hyphens or underscores. It cannot be changed later and"
                + " is never used again, even after the workspace is deleted.",
            Find(cli, "workspaces", "create").Arguments.Single().Description);

        Command edit = Find(cli, "workspace", "edit");
        Assert.Equal(["--name", "--consent-mode"], edit.Options.Select(option => option.Name).ToArray());
        Assert.Equal("The new display name, up to 200 characters.", Description(edit, "--name"));
        Assert.Equal(
            "What the links of the workspace may collect about their visitors: off, aggregate_only or full. Matching installs to clicks"
                + " (deferred deep linking) needs full.",
            Description(edit, "--consent-mode"));

        Command create = Find(cli, "workspaces", "create");
        Assert.Equal("The display name, up to 200 characters. Default: the slug.", Description(create, "--name"));
        Assert.Equal(
            "What the links of the workspace may collect about their visitors: off, aggregate_only or full. Default: the server's"
                + " setting, aggregate_only unless the server sets another.",
            Description(create, "--consent-mode"));

        Command editAny = Find(cli, "workspaces", "edit");
        Assert.Equal(["--name", "--consent-mode", "--suspend", "--activate"], editAny.Options.Select(option => option.Name).ToArray());
        Assert.Equal(
            "Suspend the workspace: its API keys, SDK keys and sign-ins stop working and its links answer 404 until it is active again."
                + " Asks first unless --yes is given. Excludes --activate.",
            Description(editAny, "--suspend"));
        Assert.Equal("Make a suspended workspace active again. Excludes --suspend.", Description(editAny, "--activate"));
        Assert.Equal("Include deleted workspaces.", Description(Find(cli, "workspaces", "list"), "--all"));
    }

    [Theory]
    [InlineData("workspace", "edit")]
    [InlineData("workspaces", "create", "acme")]
    [InlineData("workspaces", "edit", "acme")]
    public async Task Help_labels_the_values_and_never_lists_the_completions_in_the_label(params string[] path)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync([.. path, "--help"]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("--name <name>", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--consent-mode <off|aggregate_only|full>", cli.Stdout, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Export_help_labels_the_file()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("export", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("-o, --file <path|->", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--force", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("workspace", "edit")]
    [InlineData("workspaces", "create")]
    [InlineData("workspaces", "edit")]
    public void The_consent_mode_completes_to_the_three_modes(params string[] path)
    {
        using CliHarness cli = new();
        Command command = Find(cli, path);
        Option consentMode = command.Options.Single(option => option.Name == "--consent-mode");
        CompletionContext context = cli.CreateContext([.. path, "--consent-mode", string.Empty]).Parse.GetCompletionContext();

        string[] values = consentMode.CompletionSources
            .SelectMany(source => source(context))
            .Select(item => item.Label)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["aggregate_only", "full", "off"], values);
    }

    [Fact]
    public void The_root_lists_workspace_workspaces_and_export_after_keys()
    {
        using CliHarness cli = new();
        string[] names = cli.CreateContext().Parse.RootCommandResult.Command.Subcommands.Select(command => command.Name).ToArray();

        int keys = Array.IndexOf(names, "keys");
        Assert.True(keys >= 0);
        Assert.Equal(keys + 1, Array.IndexOf(names, "workspace"));
        Assert.Equal(keys + 2, Array.IndexOf(names, "workspaces"));
        Assert.True(Array.IndexOf(names, "export") > keys + 2);
    }

    private static string? Description(Command command, string option) =>
        command.Options.Single(candidate => candidate.Name == option).Description;

    private static Command Find(CliHarness cli, params string[] path)
    {
        Command command = cli.CreateContext().Parse.RootCommandResult.Command;
        foreach (string name in path)
        {
            command = command.Subcommands.Single(candidate => candidate.Name == name);
        }

        return command;
    }
}
