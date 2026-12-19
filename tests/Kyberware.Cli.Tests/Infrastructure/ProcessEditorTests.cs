using System.Runtime.InteropServices;
using System.Text;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Infrastructure.Editing;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>Starts real processes: a shell command on Unix, a batch file on Windows.</summary>
public sealed class ProcessEditorTests : IDisposable
{
    private readonly ScratchDirectory _scratch = new();

    [Fact]
    public async Task Unix_runs_the_command_with_the_file_as_the_last_argument()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "The shell command runs on Unix only.");
        string file = WriteFile("rules-7319422148110589953.yaml", "rules: []\n");
        ProcessEditor editor = new(Environment(("KYBERWARE_EDITOR", "sh -c 'printf x >> \"$0\"'")));

        EditorRun run = await editor.EditAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.True(run.Elapsed >= TimeSpan.Zero);
        Assert.Equal("rules: []\nx", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal("sh -c 'printf x >> \"$0\"'", editor.DisplayName);
    }

    [Fact]
    public async Task Unix_reports_a_non_zero_exit_code()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "The shell command runs on Unix only.");
        string file = WriteFile("rules.yaml", "rules: []\n");
        ProcessEditor editor = new(Environment(("EDITOR", "sh -c 'exit 3'")));

        EditorRun run = await editor.EditAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(3, run.ExitCode);
        Assert.Equal("rules: []\n", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Windows_runs_a_batch_file_found_on_path_by_its_bare_name_through_cmd()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Batch files run on Windows only.");
        string bin = Path.Combine(_scratch.FullPath, "editor bin");
        Directory.CreateDirectory(bin);
        await File.WriteAllTextAsync(
            Path.Combine(bin, "kybedit.cmd"),
            "@echo off\r\necho x>>%1\r\nexit /b 0\r\n",
            Encoding.ASCII,
            TestContext.Current.CancellationToken);
        string file = WriteFile("rules with space.yaml", "rules: []\n");
        ProcessEditor editor = new(Environment(("KYBERWARE_EDITOR", "kybedit"), ("PATH", bin), ("PATHEXT", ".COM;.EXE;.BAT;.CMD")));

        EditorRun run = await editor.EditAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("rules: []\nx\r\n", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Windows_reports_a_non_zero_exit_code_of_a_batch_file()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Batch files run on Windows only.");
        string bin = Path.Combine(_scratch.FullPath, "bin");
        Directory.CreateDirectory(bin);
        await File.WriteAllTextAsync(
            Path.Combine(bin, "kybfail.cmd"),
            "@echo off\r\nexit /b 3\r\n",
            Encoding.ASCII,
            TestContext.Current.CancellationToken);
        string file = WriteFile("rules.yaml", "rules: []\n");
        ProcessEditor editor = new(Environment(("VISUAL", "kybfail --wait"), ("PATH", bin), ("PATHEXT", ".COM;.EXE;.BAT;.CMD")));

        EditorRun run = await editor.EditAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(3, run.ExitCode);
    }

    [Fact]
    public async Task A_program_that_is_not_on_path_cannot_be_started()
    {
        string file = WriteFile("rules.yaml", "rules: []\n");
        string bin = Path.Combine(_scratch.FullPath, "empty-bin");
        Directory.CreateDirectory(bin);
        ProcessEditor editor = new(Environment(("KYBERWARE_EDITOR", "no-such-editor-kyb --wait"), ("PATH", bin)));

        CliException error = await Assert.ThrowsAsync<CliException>(() => editor.EditAsync(file, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "The editor \"no-such-editor-kyb --wait\" could not be started: no-such-editor-kyb was not found in the directories of PATH.",
            error.Message);
        Assert.Equal("Set KYBERWARE_EDITOR, VISUAL or EDITOR to an editor command, for example \"code --wait\".", error.Hint);
    }

    [Fact]
    public async Task A_cancelled_token_stops_before_the_editor_starts()
    {
        string file = WriteFile("rules.yaml", "rules: []\n");
        ProcessEditor editor = new(Environment(("KYBERWARE_EDITOR", "no-such-editor-kyb")));
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editor.EditAsync(file, cancelled.Token));
    }

    public void Dispose() => _scratch.Dispose();

    /// <summary>An environment of the real platform with the real PATH unless a variable replaces it.</summary>
    private CliEnvironment Environment(params (string Name, string Value)[] variables)
    {
        Dictionary<string, string?> all = new(StringComparer.Ordinal)
        {
            ["PATH"] = System.Environment.GetEnvironmentVariable("PATH"),
        };
        foreach ((string name, string value) in variables)
        {
            all[name] = value;
        }

        OSPlatform platform = OperatingSystem.IsWindows() ? OSPlatform.Windows
            : OperatingSystem.IsMacOS() ? OSPlatform.OSX
            : OSPlatform.Linux;
        return _scratch.CreateEnvironment(platform, all);
    }

    private string WriteFile(string name, string text)
    {
        string path = Path.Combine(_scratch.FullPath, name);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
