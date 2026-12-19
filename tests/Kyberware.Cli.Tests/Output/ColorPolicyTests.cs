using System.Globalization;
using System.Runtime.InteropServices;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class ColorPolicyTests
{
    [Theory]
    [InlineData(null, null, false, false, true)]
    [InlineData(null, "xterm-256color", false, false, true)]
    [InlineData("1", null, false, false, false)]
    [InlineData("false", null, false, false, false)]
    [InlineData("", null, false, false, true)]
    [InlineData(null, null, true, false, false)]
    [InlineData(null, null, false, true, false)]
    [InlineData(null, "dumb", false, false, false)]
    public void Colors_follow_no_color_the_flag_redirection_and_term(
        string? noColor,
        string? term,
        bool noColorFlag,
        bool redirected,
        bool expected)
    {
        CliEnvironment environment = CreateEnvironment(noColor, term);

        Assert.Equal(expected, ColorPolicy.UseColors(environment, noColorFlag, redirected));
    }

    [Fact]
    public void No_color_variable_keeps_every_escape_sequence_out_of_both_streams()
    {
        bool colors = ColorPolicy.UseColors(CreateEnvironment("1", "xterm-256color"), noColorFlag: false, redirected: false);

        (string stdout, string stderr) = WriteEverything(colors);

        Assert.False(colors);
        Assert.DoesNotContain(OutputSamples.Esc, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc, stderr, StringComparison.Ordinal);
        Assert.Contains("✓ Signed in.", stdout, StringComparison.Ordinal);
        Assert.Contains("✗ Failed.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void No_color_flag_keeps_every_escape_sequence_out_of_both_streams()
    {
        bool colors = ColorPolicy.UseColors(CreateEnvironment(null, "xterm-256color"), noColorFlag: true, redirected: false);

        (string stdout, string stderr) = WriteEverything(colors);

        Assert.False(colors);
        Assert.DoesNotContain(OutputSamples.Esc, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(OutputSamples.Esc, stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Colors_on_do_write_escape_sequences()
    {
        // The counterpart of the two tests above, so they cannot pass for the wrong reason.
        bool colors = ColorPolicy.UseColors(CreateEnvironment(null, "xterm-256color"), noColorFlag: false, redirected: false);

        (string stdout, string stderr) = WriteEverything(colors);

        Assert.True(colors);
        Assert.Contains(OutputSamples.Esc, stdout, StringComparison.Ordinal);
        Assert.Contains(OutputSamples.Esc, stderr, StringComparison.Ordinal);
    }

    private static CliEnvironment CreateEnvironment(string? noColor, string? term)
    {
        Dictionary<string, string?> variables = new(StringComparer.Ordinal);
        if (noColor is not null)
        {
            variables[CliEnvironment.NoColorVariable] = noColor;
        }

        if (term is not null)
        {
            variables[ColorPolicy.TerminalVariable] = term;
        }

        return new CliEnvironment(variables, OSPlatform.Linux, false, false, false, "/home/tester");
    }

    private static (string Stdout, string Stderr) WriteEverything(bool colors)
    {
        using StringWriter stdout = new(CultureInfo.InvariantCulture);
        using StringWriter stderr = new(CultureInfo.InvariantCulture);
        OutputWriter output = new(ConsoleFactory.Create(stdout, colors), ConsoleFactory.Create(stderr, colors), OutputFormat.Table);

        output.WriteList(OutputSamples.Links(), OutputSamples.LinkColumns);
        output.WriteDetails(OutputSamples.Tenant(), [("Server", "https://go.example.com"), ("Workspace", null)]);
        output.Success("Signed in.");
        output.Info("Using profile default.");
        output.Warning("The key expires tomorrow.");
        output.Error(new CliError("Failed.", "Try again.", ExitCodes.ServerError), verbose: true, traceId: "0HN8TRACE");

        return (stdout.ToString(), stderr.ToString());
    }
}
