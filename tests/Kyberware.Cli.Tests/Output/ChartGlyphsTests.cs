using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class ChartGlyphsTests
{
    [Fact]
    public void A_windows_terminal_that_no_other_terminal_marks_is_the_classic_console()
    {
        CliEnvironment environment = CreateEnvironment(OSPlatform.Windows, redirected: false);

        Assert.True(ChartGlyphs.IsClassicConsole(environment));
        Assert.Same(ChartGlyphs.Basic, ChartGlyphs.For(environment));
    }

    [Theory]
    [InlineData(ChartGlyphs.WindowsTerminalVariable, "0a1b2c3d")]
    [InlineData(ChartGlyphs.TerminalProgramVariable, "vscode")]
    [InlineData(ChartGlyphs.TerminalTypeVariable, "xterm-256color")]
    public void A_variable_another_terminal_sets_keeps_the_full_characters(string variable, string value)
    {
        CliEnvironment environment = CreateEnvironment(OSPlatform.Windows, redirected: false, (variable, value));

        Assert.False(ChartGlyphs.IsClassicConsole(environment));
        Assert.Same(ChartGlyphs.Full, ChartGlyphs.For(environment));
    }

    [Fact]
    public void An_empty_variable_counts_as_unset()
    {
        CliEnvironment environment = CreateEnvironment(OSPlatform.Windows, redirected: false, (ChartGlyphs.WindowsTerminalVariable, string.Empty));

        Assert.Same(ChartGlyphs.Basic, ChartGlyphs.For(environment));
    }

    [Fact]
    public void Output_to_a_file_or_a_pipe_keeps_the_full_characters() =>
        Assert.Same(ChartGlyphs.Full, ChartGlyphs.For(CreateEnvironment(OSPlatform.Windows, redirected: true)));

    [Theory]
    [InlineData("LINUX")]
    [InlineData("OSX")]
    public void Other_systems_keep_the_full_characters(string platform) =>
        Assert.Same(ChartGlyphs.Full, ChartGlyphs.For(CreateEnvironment(OSPlatform.Create(platform), redirected: false)));

    [Fact]
    public void A_full_cell_splits_into_eighths_and_a_basic_one_into_halves()
    {
        Assert.Equal(8, ChartGlyphs.Full.CellParts);
        Assert.Equal(2, ChartGlyphs.Basic.CellParts);
        Assert.Equal('█', ChartGlyphs.Full.Ticks[^1]);
        Assert.Equal('█', ChartGlyphs.Basic.Ticks[^1]);
    }

    private static CliEnvironment CreateEnvironment(OSPlatform platform, bool redirected, params (string Name, string Value)[] variables) =>
        new(
            variables.ToDictionary(variable => variable.Name, string? (variable) => variable.Value, StringComparer.OrdinalIgnoreCase),
            platform,
            isInputRedirected: redirected,
            isOutputRedirected: redirected,
            isErrorRedirected: redirected,
            homeDirectory: Path.GetTempPath());
}
