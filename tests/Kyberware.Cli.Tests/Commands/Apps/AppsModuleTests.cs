namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppsModuleTests
{
    [Fact]
    public void The_apps_group_holds_its_commands_in_help_order_with_the_descriptions_of_the_spec()
    {
        using CliHarness cli = new();
        Command apps = Find(cli, "apps");

        Assert.Equal(["list", "get", "add", "edit", "remove", "sdk-keys"], apps.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions = apps.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("List the registered apps.", descriptions["list"]);
        Assert.Equal("Show one app.", descriptions["get"]);
        Assert.Equal("Register an iOS or Android app.", descriptions["add"]);
        Assert.Equal("Change an app. Only the options you give change.", descriptions["edit"]);
        Assert.Equal(
            "Remove an app with its SDK keys, its installs, and their attributions. Asks you to type its bundle id unless --yes is given.",
            descriptions["remove"]);
        Assert.Equal("Manage the keys the Kyberware SDK in your app uses.", descriptions["sdk-keys"]);
    }

    [Fact]
    public void The_sdk_keys_group_holds_list_create_and_revoke()
    {
        using CliHarness cli = new();
        Command sdkKeys = Find(cli, "apps", "sdk-keys");

        Assert.Equal(["list", "create", "revoke"], sdkKeys.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions = sdkKeys.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("List the SDK keys of an app, newest first.", descriptions["list"]);
        Assert.Equal("Create an SDK key. Its secret is shown once.", descriptions["create"]);
        Assert.Equal("Revoke an SDK key. Asks you to type its prefix unless --yes is given.", descriptions["revoke"]);
    }

    [Fact]
    public void The_arguments_carry_their_help_texts()
    {
        using CliHarness cli = new();

        Command add = Find(cli, "apps", "add");
        Assert.Equal(["platform", "bundle-id"], add.Arguments.Select(argument => argument.Name).ToArray());
        Assert.Equal(
            "The iOS bundle id or the Android package name, for example com.example.shop.",
            add.Arguments[1].Description);
        Assert.Equal(
            "The app: its bundle id or package name (com.example.shop), ios:<bundle-id>, android:<package-name>, or its id.",
            Find(cli, "apps", "get").Arguments.Single().Description);
        Assert.Equal("The SDK key: its prefix or id.", Find(cli, "apps", "sdk-keys", "revoke").Arguments[1].Description);
        Assert.Equal(
            "SHA-256 of the app signing key certificate, from Play Console under Protected with Play, Play app signing; not your upload key.",
            add.Options.Single(option => option.Name == "--fingerprint").Description);
        Assert.Equal(
            "The fingerprints Play App Signing shows for this app. The server warns when a registered fingerprint is not among them.",
            Find(cli, "apps", "edit").Options.Single(option => option.Name == "--play-signing-fingerprints").Description);
    }

    [Fact]
    public async Task Help_lists_the_app_commands_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("apps", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        int[] positions = new[] { "list", "get", "add", "edit", "remove", "sdk-keys" }
            .Select(name => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "An app command is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
    }

    [Theory]
    [InlineData("add", "android", "com.example.shop")]
    [InlineData("edit", "com.example.shop")]
    public async Task There_is_no_option_for_a_minimum_app_version(params string[] command)
    {
        // It was stored for reference only. The command stops, so nobody relies on a value without an effect.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["apps", .. command, "--min-version", "2.0"]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("--min-version", cli.Stderr, StringComparison.Ordinal);
        Assert.Empty(cli.Requests);
    }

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
