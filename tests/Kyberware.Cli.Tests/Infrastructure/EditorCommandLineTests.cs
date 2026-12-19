using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Infrastructure.Editing;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class EditorCommandLineTests : IDisposable
{
    private readonly ScratchDirectory _scratch = new();

    [Fact]
    public void Kyberware_editor_wins_over_visual_and_editor()
    {
        CliEnvironment environment = Environment(OSPlatform.Linux, ("KYBERWARE_EDITOR", " code --wait "), ("VISUAL", "nano"), ("EDITOR", "vim"));

        Assert.Equal("code --wait", EditorCommandLine.Resolve(environment));
    }

    [Fact]
    public void A_blank_variable_counts_as_unset()
    {
        CliEnvironment visual = Environment(OSPlatform.Linux, ("KYBERWARE_EDITOR", "   "), ("VISUAL", "nano"), ("EDITOR", "vim"));
        CliEnvironment editor = Environment(OSPlatform.Linux, ("VISUAL", " "), ("EDITOR", "vim"));

        Assert.Equal("nano", EditorCommandLine.Resolve(visual));
        Assert.Equal("vim", EditorCommandLine.Resolve(editor));
    }

    [Fact]
    public void Without_a_variable_the_platform_default_is_used()
    {
        Assert.Equal("notepad.exe", EditorCommandLine.Resolve(Environment(OSPlatform.Windows)));
        Assert.Equal("vi", EditorCommandLine.Resolve(Environment(OSPlatform.Linux)));
        Assert.Equal("vi", EditorCommandLine.Resolve(Environment(OSPlatform.OSX)));
    }

    [Theory]
    [InlineData("code --wait", false, new[] { "code", "--wait" })]
    [InlineData("  subl   -w  ", false, new[] { "subl", "-w" })]
    [InlineData("vim -c 'set ft=yaml'", false, new[] { "vim", "-c", "set ft=yaml" })]
    [InlineData("my\\ editor --flag", false, new[] { "my editor", "--flag" })]
    [InlineData("sh -c \"printf \\\"x\\\"\"", false, new[] { "sh", "-c", "printf \"x\"" })]
    [InlineData("sh -c 'printf x >> \"$0\"'", false, new[] { "sh", "-c", "printf x >> \"$0\"" })]
    [InlineData("edit \"\" --flag", false, new[] { "edit", "", "--flag" })]
    [InlineData("\"C:\\Program Files\\Microsoft VS Code\\bin\\code.cmd\" --wait", true, new[] { "C:\\Program Files\\Microsoft VS Code\\bin\\code.cmd", "--wait" })]
    [InlineData("C:\\tools\\edit.exe -n", true, new[] { "C:\\tools\\edit.exe", "-n" })]
    [InlineData("'C:\\My Tools\\edit.exe'", true, new[] { "C:\\My Tools\\edit.exe" })]
    public void Split_follows_the_quoting_rules_of_the_platform(string commandLine, bool windows, string[] expected) =>
        Assert.Equal(expected, EditorCommandLine.Split(commandLine, windows, _ => false));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_command_line_splits_into_nothing(string commandLine) =>
        Assert.Empty(EditorCommandLine.Split(commandLine, windows: false, _ => false));

    [Fact]
    public void An_unquoted_windows_path_with_spaces_is_one_program_when_the_file_exists()
    {
        const string Program = "C:\\Program Files\\Notepad++\\notepad++.exe";

        Assert.Equal(new[] { Program }, EditorCommandLine.Split(" " + Program + " ", windows: true, path => path == Program));
        Assert.Equal(
            new[] { "C:\\Program", "Files\\Notepad++\\notepad++.exe" },
            EditorCommandLine.Split(Program, windows: true, _ => false));
    }

    [Fact]
    public void A_bare_name_is_found_in_the_path_directories_in_order()
    {
        string first = Directory("first");
        string second = Directory("second");
        string program = Path.Combine(second, "myedit");
        CliEnvironment environment = Environment(OSPlatform.Linux, ("PATH", first + Path.PathSeparator + second));

        Assert.Equal(program, EditorCommandLine.ResolveProgram("myedit", environment, path => path == program));
    }

    [Fact]
    public void A_decoy_in_the_current_directory_is_never_used()
    {
        string bin = Directory("bin");
        string decoy = Path.Combine(System.IO.Directory.GetCurrentDirectory(), "myedit");
        CliEnvironment environment = Environment(
            OSPlatform.Linux,
            ("PATH", "." + Path.PathSeparator + string.Empty + Path.PathSeparator + bin));

        Assert.Null(EditorCommandLine.ResolveProgram("myedit", environment, path => path == decoy || path == Path.Combine(".", "myedit")));
    }

    [Fact]
    public void Windows_tries_every_pathext_extension_and_takes_a_known_extension_as_given()
    {
        string bin = Directory("bin");
        string code = Path.Combine(bin, "code.cmd");
        string notepad = Path.Combine(bin, "notepad.exe");
        CliEnvironment environment = Environment(OSPlatform.Windows, ("PATH", "\"" + bin + "\""), ("PATHEXT", ".COM;.EXE;.BAT;.CMD"));

        // Windows compares file names ignoring case, so PATHEXT's ".CMD" finds code.cmd.
        Assert.Equal(
            code,
            EditorCommandLine.ResolveProgram("code", environment, path => string.Equals(path, code, StringComparison.OrdinalIgnoreCase)),
            ignoreCase: true);
        Assert.Equal(notepad, EditorCommandLine.ResolveProgram("notepad.exe", environment, path => path == notepad));
        Assert.Null(EditorCommandLine.ResolveProgram("code", environment, path => path == Path.Combine(bin, "code")));
    }

    [Fact]
    public void A_rooted_path_is_taken_as_it_is_and_a_relative_path_is_made_absolute()
    {
        string rooted = Path.Combine(_scratch.FullPath, "tools", "edit");
        CliEnvironment environment = Environment(OSPlatform.Linux);

        Assert.Equal(rooted, EditorCommandLine.ResolveProgram(rooted, environment, _ => false));
        Assert.Equal(
            Path.GetFullPath(Path.Combine("tools", "edit")),
            EditorCommandLine.ResolveProgram("tools/edit", environment, _ => false));
    }

    [Fact]
    public void Nothing_is_found_without_a_path()
    {
        Assert.Null(EditorCommandLine.ResolveProgram("vi", Environment(OSPlatform.Linux), _ => true));
    }

    public void Dispose() => _scratch.Dispose();

    private CliEnvironment Environment(OSPlatform platform, params (string Name, string Value)[] variables)
    {
        Dictionary<string, string?> all = new(StringComparer.Ordinal);
        foreach ((string name, string value) in variables)
        {
            all[name] = value;
        }

        return _scratch.CreateEnvironment(platform, all);
    }

    private string Directory(string name)
    {
        string path = Path.Combine(_scratch.FullPath, name);
        System.IO.Directory.CreateDirectory(path);
        return path;
    }
}
