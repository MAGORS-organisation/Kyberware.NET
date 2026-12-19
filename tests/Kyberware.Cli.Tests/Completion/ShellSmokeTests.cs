using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Commands.Links;
using Kyberware.Cli.Completion;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Completion;

/// <summary>
/// The four scripts end to end, out of process: each shell loads the script <c>kyberware completion</c> prints and
/// completes through the CLI apphost in the test output (its directory first on <c>PATH</c>), which reads the two
/// fixture profiles from <c>KYBERWARE_CONFIG_DIR</c>. Each test is skipped when its shell is missing. bash, zsh and fish
/// run on Linux and macOS only: Git Bash on Windows needs path conversion for <c>PATH</c> and the apphost, and the
/// script was checked there by hand. Expected subcommands and descriptions are read from the real tree, never written
/// as literals. The tests run on their own (<see cref="ShellSmokeRunsAlone"/>).
/// </summary>
[Collection(ShellSmokeRunsAlone.Name)]
public sealed class ShellSmokeTests
{
    /// <summary>The variable that names the file the stub program appends its arguments to.</summary>
    private const string ArgvLogVariable = "KYBERWARE_ARGV_LOG";

    /// <summary>The line the stub program writes after the arguments of one call.</summary>
    private const string EndOfCall = "--- end of call ---";

    /// <summary>A key typed before the program word, which must never reach the program's arguments.</summary>
    private const string ProbeKey = "kyb_argv_probe";

    /// <summary>
    /// Sets the completion variables as bash 5.2 would (from the arguments: script, <c>COMP_LINE</c>, the command word,
    /// <c>COMP_CWORD</c>, then <c>COMP_WORDS</c>), replaces <c>compopt</c> with a function that prints its arguments, calls
    /// <c>_kyberware</c> with bash's own three arguments and prints <c>COMPREPLY</c>.
    /// </summary>
    private const string BashDriver = """
        script=$1
        COMP_LINE=$2
        program=$3
        COMP_CWORD=$4
        shift 4
        COMP_WORDS=("$@")
        COMP_POINT=${#COMP_LINE}
        COMP_WORDBREAKS=$' \t\n"\'><=;|&(:'
        . "$script"
        compopt() {
            printf 'COMPOPT %s\n' "$*"
        }
        COMPREPLY=()
        current=${COMP_WORDS[COMP_CWORD]}
        previous=
        if (( COMP_CWORD > 0 )); then
            previous=${COMP_WORDS[COMP_CWORD-1]}
        fi
        _kyberware "$program" "$current" "$previous"
        for reply in "${COMPREPLY[@]}"; do
            printf 'REPLY %s\n' "$reply"
        done
        """;

    /// <summary>
    /// Sources the script (its compinit warning goes to standard error), replaces <c>_describe</c> with a function that
    /// prints its options and then the array its last argument names, and <c>_files</c> with one that prints
    /// <c>FILES</c>; sets <c>words</c>, <c>CURRENT</c> and <c>PREFIX</c> from the arguments and calls <c>_kyberware</c>.
    /// </summary>
    private const string ZshDriver = """
        script=$1
        CURRENT=$2
        PREFIX=$3
        shift 3
        words=("$@")
        typeset -A compstate
        source "$script"
        _describe() {
          print -r -- "DESCRIBE ${(j: :)argv[1,-2]}"
          local name=$argv[-1]
          print -rl -- "${(@P)name}"
        }
        _files() {
          print -r -- FILES
        }
        _kyberware
        """;

    /// <summary>Sources the script and prints fish's own completions of the line.</summary>
    private const string FishDriver = """
        source $argv[1]
        complete --do-complete=$argv[2]
        """;

    /// <summary>
    /// Dot-sources the script and completes every line of <c>KYBERWARE_TEST_LINES</c> through <c>TabExpansion2</c>,
    /// printing each match's completion text and tool tip, and <c>$LASTEXITCODE</c>, which was 7 before.
    /// </summary>
    private const string PowerShellDriver = """
        $ErrorActionPreference = 'Stop'
        . $env:KYBERWARE_TEST_SCRIPT
        foreach ($line in ($env:KYBERWARE_TEST_LINES -split "`n")) {
            $global:LASTEXITCODE = 7
            $result = TabExpansion2 -inputScript $line -cursorColumn $line.Length
            [Console]::Out.WriteLine('CASE ' + $line)
            foreach ($match in $result.CompletionMatches) {
                [Console]::Out.WriteLine('MATCH ' + $match.CompletionText + "`t" + $match.ToolTip)
            }
            [Console]::Out.WriteLine('EXIT ' + $global:LASTEXITCODE)
        }
        """;

    /// <summary>A stand-in for kyberware that records its arguments, one per line, and offers <c>links</c>.</summary>
    private const string StubProgram = """
        #!/bin/sh
        for argument in "$@"; do
          printf '%s\n' "$argument" >> "$KYBERWARE_ARGV_LOG"
        done
        printf '%s\n' '--- end of call ---' >> "$KYBERWARE_ARGV_LOG"
        printf 'links\n'
        """;

    /// <summary>The menu text of <c>links</c>, as the CLI derives it from the tree's help text.</summary>
    private static string LinksDescription => CompletionProtocol.Describe(LinksModule.Description) ?? string.Empty;

    [Fact]
    public async Task Bash_turns_the_answer_into_its_completions_in_the_cli_order()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("bash runs on Linux and macOS: Git Bash on Windows needs path conversion for PATH and the apphost.");
        }

        List<string> shells = ShellLocator.FindAll("bash", "/bin/bash");
        if (shells.Count == 0)
        {
            Assert.Skip("bash is not installed.");
        }

        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Rig rig = await RigAsync(cli, "bash", "kyberware.bash", "driver.bash", BashDriver, ShellEnvironment(cli, ApphostDirectory()));
        string[] links = Subcommands(cli, "links");
        string staging = CompletionFixtures.StagingServer["https:".Length..];

        foreach (string bash in shells)
        {
            // A wrapper of bash-completion (sudo) starts COMP_LINE with a blank; the answers stay the same.
            foreach (string lead in new[] { string.Empty, " " })
            {
                string label = lead.Length == 0 ? bash : bash + " (COMP_LINE with a leading blank)";

                ShellRun li = await RunBashAsync(bash, rig, lead + "kyberware li", "kyberware", "li");
                AssertLines(["links"], Replies(li), li, label + ", kyberware li");

                ShellRun scope = await RunBashAsync(
                    bash,
                    rig,
                    lead + "kyberware keys create --scope links:r",
                    "kyberware",
                    "keys",
                    "create",
                    "--scope",
                    "links",
                    ":",
                    "r");
                AssertLines(["read"], Replies(scope), scope, label + ", keys create --scope links:r");

                ShellRun server = await RunBashAsync(
                    bash,
                    rig,
                    lead + "kyberware --server https://st",
                    "kyberware",
                    "--server",
                    "https",
                    ":",
                    "//st");
                AssertLines([staging], Replies(server), server, label + ", --server https://st");

                ShellRun profiles = await RunBashAsync(
                    bash,
                    rig,
                    lead + "kyberware profile use ",
                    "kyberware",
                    "profile",
                    "use",
                    string.Empty);
                AssertLines(["default", "staging"], Replies(profiles), profiles, label + ", profile use");

                ShellRun group = await RunBashAsync(bash, rig, lead + "kyberware links ", "kyberware", "links", string.Empty);
                AssertLines(links, Replies(group), group, label + ", links");
                Assert.Contains("COMPOPT -o nosort", group.Lines);
            }
        }
    }

    [Fact]
    public async Task Zsh_turns_the_answer_into_its_completions_in_the_cli_order()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("zsh runs on Linux and macOS.");
        }

        if (ShellLocator.Find("zsh", "/bin/zsh") is not { } zsh)
        {
            Assert.Skip("zsh is not installed.");
            return;
        }

        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Rig rig = await RigAsync(cli, "zsh", "kyberware.zsh", "driver.zsh", ZshDriver, ShellEnvironment(cli, ApphostDirectory()));

        ShellRun li = await RunZshAsync(zsh, rig, "li", "kyberware", "li");
        AssertLines(["DESCRIBE -V kyberware", "links:" + LinksDescription], li.Lines, li, "zsh, kyberware li");

        ShellRun scope = await RunZshAsync(zsh, rig, "links:", "kyberware", "keys", "create", "--scope", "links:");
        AssertLines(["DESCRIBE -V kyberware", @"links\:read", @"links\:write"], scope.Lines, scope, "zsh, keys create --scope links:");

        ShellRun file = await RunZshAsync(zsh, rig, string.Empty, "kyberware", "links", "qr", "autumn", "-o", string.Empty);
        AssertLines(["FILES"], file.Lines, file, "zsh, links qr autumn -o");

        ShellRun group = await RunZshAsync(zsh, rig, string.Empty, "kyberware", "links", string.Empty);
        AssertLines(
            ["DESCRIBE -V kyberware", .. Subcommands(cli, "links")],
            group.Lines.Select(line => line.Split(':')[0]),
            group,
            "zsh, links");
    }

    [Fact]
    public async Task Fish_turns_the_answer_into_its_completions_in_the_cli_order()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("fish runs on Linux and macOS.");
        }

        if (ShellLocator.Find("fish") is not { } fish)
        {
            Assert.Skip("fish is not installed.");
            return;
        }

        Version version = await FishVersionAsync(fish);
        if (version < new Version(3, 0))
        {
            Assert.Skip("The fish script needs fish 3.0 or later; this is " + version + ".");
        }

        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Rig rig = await RigAsync(cli, "fish", "kyberware.fish", "driver.fish", FishDriver, FishEnvironment(cli, ApphostDirectory()));

        ShellRun li = await RunFishAsync(fish, version, rig, "kyberware li");
        AssertLines(["links\t" + LinksDescription], li.Lines, li, "fish, kyberware li");

        ShellRun output = await RunFishAsync(fish, version, rig, "kyberware --output ");
        AssertLines(["table", "json", "yaml", "csv"], output.Lines, output, "fish, --output");

        ShellRun group = await RunFishAsync(fish, version, rig, "kyberware links ");
        AssertLines(Subcommands(cli, "links"), group.Lines.Select(line => line.Split('\t')[0]), group, "fish, links");
    }

    [Fact]
    public async Task PowerShell_turns_the_answer_into_completion_results_in_the_cli_order()
    {
        List<(string Program, string[] Arguments)> shells = PowerShells();
        if (shells.Count == 0)
        {
            Assert.Skip("Neither pwsh nor Windows PowerShell is installed.");
        }

        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        const string Title = "kyberware links create --title \"My link\" --j";
        string[] lines = ["kyberware li", "kyberware --ou", Title, "kyberware profile use ", "kyberware links "];
        Dictionary<string, string?> environment = ShellEnvironment(cli, ApphostDirectory());
        Rig rig = await RigAsync(cli, "powershell", "kyberware-completion.ps1", "driver.ps1", PowerShellDriver, environment);
        environment["KYBERWARE_TEST_SCRIPT"] = rig.Script;
        environment["KYBERWARE_TEST_LINES"] = string.Join('\n', lines);
        string[] links = Subcommands(cli, "links");

        foreach ((string program, string[] arguments) in shells)
        {
            ShellRun run = await ShellRun.RunAsync(program, [.. arguments, "-File", rig.Driver], environment);
            AssertRan(run, program);
            Dictionary<string, List<string>> cases = PowerShellCases(run);

            AssertLines(["links\t" + LinksDescription], Matches(cases, "kyberware li"), run, program + ", kyberware li");
            AssertLines(["--output"], Texts(cases, "kyberware --ou"), run, program + ", kyberware --ou");
            AssertLines(["--json"], Texts(cases, Title), run, program + ", a quoted title before --j");
            AssertLines(["default", "staging"], Texts(cases, "kyberware profile use "), run, program + ", profile use");
            AssertLines(links, Texts(cases, "kyberware links "), run, program + ", links");
            foreach (string line in lines)
            {
                // The script restores $LASTEXITCODE, which the driver set to 7 before each completion.
                List<string> output = cases.TryGetValue(line, out List<string>? found) ? found : [];
                Assert.Contains("EXIT 7", output);
            }
        }
    }

    [Fact]
    public async Task Text_typed_before_the_program_word_never_reaches_the_cli()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The POSIX shells run on Linux and macOS.");
        }

        List<string> bashes = ShellLocator.FindAll("bash", "/bin/bash");
        string? zsh = ShellLocator.Find("zsh", "/bin/zsh");
        string? fish = ShellLocator.Find("fish");
        Version fishVersion = fish is null ? new Version(0, 0) : await FishVersionAsync(fish);
        bool fishRuns = fish is not null && fishVersion >= new Version(3, 1);
        if (bashes.Count == 0 && zsh is null && !fishRuns)
        {
            Assert.Skip("Neither bash, zsh nor fish 3.1 or later is installed.");
        }

        using CliHarness cli = new();
        string stubDirectory = Path.Combine(cli.ScratchPath, "stub");
        Directory.CreateDirectory(stubDirectory);
        string stub = Path.Combine(stubDirectory, "kyberware");
        File.WriteAllText(stub, StubProgram.ReplaceLineEndings("\n"));
        MakeExecutable(stub);
        string log = Path.Combine(cli.ScratchPath, "argv.log");
        string assignment = "KYBERWARE_API_KEY=" + ProbeKey;
        const string QuotedAssignment = "KYBERWARE_API_KEY=\"kyb_argv probe\"";

        foreach (string bash in bashes)
        {
            Dictionary<string, string?> environment = ShellEnvironment(cli, stubDirectory);
            environment[ArgvLogVariable] = log;
            Rig rig = await RigAsync(cli, "bash", "prefix.bash", "prefix-driver.bash", BashDriver, environment);
            int before = Calls(log).Count;

            // bash splits COMP_WORDS at '=', and $1 is the command it completes for.
            await RunBashAsync(bash, rig, assignment + " kyberware li", "KYBERWARE_API_KEY", "=", ProbeKey, "kyberware", "li");
            await RunBashAsync(
                bash,
                rig,
                "A=1 env " + assignment + " kyberware li",
                "A",
                "=",
                "1",
                "env",
                "KYBERWARE_API_KEY",
                "=",
                ProbeKey,
                "kyberware",
                "li");
            Assert.Equal(before + 2, Calls(log).Count);

            // A quoted value with a blank is not parsed by the script's expression: bash runs nothing.
            await RunBashAsync(
                bash,
                rig,
                QuotedAssignment + " kyberware li",
                "KYBERWARE_API_KEY",
                "=",
                "\"kyb_argv probe\"",
                "kyberware",
                "li");
            Assert.Equal(before + 2, Calls(log).Count);
        }

        if (zsh is not null)
        {
            Dictionary<string, string?> environment = ShellEnvironment(cli, stubDirectory);
            environment[ArgvLogVariable] = log;
            Rig rig = await RigAsync(cli, "zsh", "prefix.zsh", "prefix-driver.zsh", ZshDriver, environment);
            int before = Calls(log).Count;

            // zsh keeps each assignment in one word of words, quotes included.
            await RunZshAsync(zsh, rig, "li", assignment, "kyberware", "li");
            await RunZshAsync(zsh, rig, "li", "A=1", "env", assignment, "kyberware", "li");
            await RunZshAsync(zsh, rig, "li", QuotedAssignment, "kyberware", "li");
            Assert.Equal(before + 3, Calls(log).Count);
        }

        if (fish is not null && fishRuns)
        {
            Dictionary<string, string?> environment = FishEnvironment(cli, stubDirectory);
            environment[ArgvLogVariable] = log;
            Rig rig = await RigAsync(cli, "fish", "prefix.fish", "prefix-driver.fish", FishDriver, environment);

            await RunFishAsync(fish, fishVersion, rig, assignment + " kyberware li");
            await RunFishAsync(fish, fishVersion, rig, "A=1 env " + assignment + " kyberware li");
            // A quoted value with a blank: fish 3 hands the script the line with it, the script's expression stops at
            // the quote and nothing runs; fish 4 hands it the line without its variable overrides, so the CLI is asked
            // about the words after the program word alone. Either way the value never reaches the CLI.
            int before = Calls(log).Count;
            await RunFishAsync(fish, fishVersion, rig, QuotedAssignment + " kyberware li");
            List<List<string>> added = Calls(log).Skip(before).ToList();
            Assert.True(added.Count <= 1, "fish ran the CLI " + added.Count + " times for one completion.");
            Assert.All(added, call => Assert.StartsWith("kyberware", call[^1], StringComparison.Ordinal));
        }

        string recorded = File.Exists(log) ? await File.ReadAllTextAsync(log, TestContext.Current.CancellationToken) : string.Empty;
        Assert.DoesNotContain("kyb_argv", recorded, StringComparison.Ordinal);
        Assert.DoesNotContain("probe", recorded, StringComparison.Ordinal);
        Assert.All(
            Calls(log),
            call =>
            {
                Assert.Equal(2, call.Count);
                Assert.Equal(CompletionDirective.Token, call[0]);
                Assert.Equal(["kyberware", "li"], call[1].Split(' ', StringSplitOptions.RemoveEmptyEntries));
            });
    }

    /// <summary>
    /// Prints the script of a shell through <c>kyberware completion</c> and writes it and a driver to the scratch directory.
    /// </summary>
    private static async Task<Rig> RigAsync(
        CliHarness cli,
        string shell,
        string scriptName,
        string driverName,
        string driver,
        IReadOnlyDictionary<string, string?> environment)
    {
        cli.ClearOutput();
        int exit = await cli.RunAsync("completion", shell);
        Assert.Equal(ExitCodes.Success, exit);
        string script = cli.WriteFile(scriptName, cli.Stdout);
        cli.ClearOutput();
        return new Rig(script, cli.WriteFile(driverName, driver.ReplaceLineEndings("\n")), environment);
    }

    /// <summary>
    /// The environment of the shells: a directory first on <c>PATH</c>, the harness's configuration directory, and none
    /// of the variables that would choose a profile, a server or a key, or point PowerShell at another edition's modules.
    /// </summary>
    private static Dictionary<string, string?> ShellEnvironment(CliHarness cli, string firstOnPath) =>
        new(StringComparer.Ordinal)
        {
            ["PATH"] = firstOnPath + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            [CliEnvironment.ConfigDirectoryVariable] = cli.ConfigDirectory,
            [CliEnvironment.ProfileVariable] = null,
            [CliEnvironment.ServerVariable] = null,
            [CliEnvironment.ApiKeyVariable] = null,
            ["PSModulePath"] = null,
        };

    /// <summary>The environment of fish: also an empty configuration home, for releases without <c>--no-config</c>.</summary>
    private static Dictionary<string, string?> FishEnvironment(CliHarness cli, string firstOnPath)
    {
        string home = Path.Combine(cli.ScratchPath, "fish-config");
        Directory.CreateDirectory(home);
        Dictionary<string, string?> environment = ShellEnvironment(cli, firstOnPath);
        environment["XDG_CONFIG_HOME"] = home;
        return environment;
    }

    /// <summary>The directory of the CLI apphost next to the test assembly.</summary>
    private static string ApphostDirectory()
    {
        string directory = AppContext.BaseDirectory;
        string apphost = Path.Combine(directory, OperatingSystem.IsWindows() ? "kyberware.exe" : "kyberware");
        Assert.True(File.Exists(apphost), "The CLI apphost " + apphost + " is not in the test output.");
        return directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>Runs the bash driver: <c>COMP_CWORD</c> is the last word, and <c>$1</c> is <c>kyberware</c>.</summary>
    private static async Task<ShellRun> RunBashAsync(string bash, Rig rig, string line, params string[] words)
    {
        string cword = (words.Length - 1).ToString(CultureInfo.InvariantCulture);
        ShellRun run = await ShellRun.RunAsync(
            bash,
            ["--noprofile", "--norc", rig.Driver, rig.Script, line, "kyberware", cword, .. words],
            rig.Environment);
        AssertRan(run, bash + " completing '" + line + "'");
        return run;
    }

    /// <summary>Runs the zsh driver: <c>CURRENT</c> is the last word, <c>PREFIX</c> its typed part.</summary>
    private static async Task<ShellRun> RunZshAsync(string zsh, Rig rig, string prefix, params string[] words)
    {
        string current = words.Length.ToString(CultureInfo.InvariantCulture);
        ShellRun run = await ShellRun.RunAsync(zsh, ["-f", rig.Driver, rig.Script, current, prefix, .. words], rig.Environment);
        AssertRan(run, zsh + " completing '" + string.Join(' ', words) + "'");
        return run;
    }

    /// <summary>Runs the fish driver, with <c>--no-config</c> where the release has it (3.3 and later).</summary>
    private static Task<ShellRun> RunFishAsync(string fish, Version version, Rig rig, string line)
    {
        string[] arguments = version >= new Version(3, 3)
            ? ["--no-config", rig.Driver, rig.Script, line]
            : [rig.Driver, rig.Script, line];
        return ShellRun.RunAsync(fish, arguments, rig.Environment);
    }

    /// <summary>The release of fish, from <c>fish --version</c>; 0.0 when it cannot be read.</summary>
    private static async Task<Version> FishVersionAsync(string fish)
    {
        ShellRun run = await ShellRun.RunAsync(fish, ["--version"], new Dictionary<string, string?>(StringComparer.Ordinal));
        Match match = Regex.Match(run.Stdout + run.Stderr, @"(\d+)\.(\d+)");
        return match.Success
            ? new Version(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : new Version(0, 0);
    }

    /// <summary>pwsh everywhere it is installed, and Windows PowerShell 5.1 on Windows.</summary>
    private static List<(string Program, string[] Arguments)> PowerShells()
    {
        string[] arguments = OperatingSystem.IsWindows()
            ? ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass"]
            : ["-NoProfile", "-NonInteractive"];
        List<(string Program, string[] Arguments)> shells = [];
        if (ShellLocator.Find("pwsh") is { } pwsh)
        {
            shells.Add((pwsh, arguments));
        }

        if (OperatingSystem.IsWindows())
        {
            string windowsPowerShell = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            if (ShellLocator.Find("powershell", windowsPowerShell) is { } powershell)
            {
                shells.Add((powershell, arguments));
            }
        }

        return shells;
    }

    /// <summary>The output of the PowerShell driver, by completed line: its <c>MATCH</c> and <c>EXIT</c> lines.</summary>
    private static Dictionary<string, List<string>> PowerShellCases(ShellRun run)
    {
        Dictionary<string, List<string>> cases = new(StringComparer.Ordinal);
        List<string>? current = null;
        foreach (string line in run.Lines)
        {
            if (line.StartsWith("CASE ", StringComparison.Ordinal))
            {
                current = [];
                cases[line["CASE ".Length..]] = current;
            }
            else
            {
                current?.Add(line);
            }
        }

        return cases;
    }

    /// <summary>The matches of one completed line, each as <c>text&lt;TAB&gt;tool tip</c>.</summary>
    private static IEnumerable<string> Matches(Dictionary<string, List<string>> cases, string line) =>
        cases.TryGetValue(line, out List<string>? output)
            ? output.Where(entry => entry.StartsWith("MATCH ", StringComparison.Ordinal)).Select(entry => entry["MATCH ".Length..])
            : [];

    /// <summary>The completion texts of one completed line.</summary>
    private static IEnumerable<string> Texts(Dictionary<string, List<string>> cases, string line) =>
        Matches(cases, line).Select(match => match.Split('\t')[0]);

    /// <summary>The values bash would offer: the <c>REPLY</c> lines of the driver.</summary>
    private static IEnumerable<string> Replies(ShellRun run) =>
        run.Lines.Where(line => line.StartsWith("REPLY ", StringComparison.Ordinal)).Select(line => line["REPLY ".Length..]);

    /// <summary>The visible subcommands of a root command, in tree order.</summary>
    private static string[] Subcommands(CliHarness cli, string name) =>
        cli.CreateContext().Parse.RootCommandResult.Command.Subcommands
            .Single(command => command.Name == name)
            .Subcommands.Where(command => !command.Hidden)
            .Select(command => command.Name)
            .ToArray();

    /// <summary>The calls the stub program recorded, each as its list of arguments.</summary>
    private static List<List<string>> Calls(string log)
    {
        List<List<string>> calls = [];
        if (!File.Exists(log))
        {
            return calls;
        }

        List<string> current = [];
        foreach (string line in File.ReadAllLines(log))
        {
            if (line == EndOfCall)
            {
                calls.Add(current);
                current = [];
            }
            else
            {
                current.Add(line);
            }
        }

        return calls;
    }

    /// <summary>Lets the owner run a file; Windows has no such mode.</summary>
    private static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Fails with the shell's standard error when it did not end with exit code 0.</summary>
    private static void AssertRan(ShellRun run, string context)
    {
        if (run.ExitCode != 0)
        {
            Assert.Fail(context + " ended with exit code " + run.ExitCode + ". Standard error: " + run.Stderr);
        }
    }

    /// <summary>Compares lines in order, naming the shell and the case and showing standard error when they differ.</summary>
    private static void AssertLines(IEnumerable<string> expected, IEnumerable<string> actual, ShellRun run, string context)
    {
        string[] wanted = expected.ToArray();
        string[] got = actual.ToArray();
        if (!wanted.SequenceEqual(got, StringComparer.Ordinal))
        {
            Assert.Fail(
                context + ": expected [" + string.Join(" | ", wanted) + "] but got [" + string.Join(" | ", got) + "]. Standard error: "
                    + run.Stderr);
        }
    }

    /// <summary>The files and the environment of one shell's runs.</summary>
    /// <param name="Script">The completion script as <c>kyberware completion</c> printed it.</param>
    /// <param name="Driver">The script that loads it and calls the shell's completion.</param>
    /// <param name="Environment">The environment of every run.</param>
    private sealed record Rig(string Script, string Driver, IReadOnlyDictionary<string, string?> Environment);
}
