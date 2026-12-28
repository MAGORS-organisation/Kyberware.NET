using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Watch;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>Standard output, and standard error, as a file on a full disk.</summary>
public sealed class FailedOutputTests
{
    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task A_list_that_cannot_be_written_ends_with_its_reason_and_exit_code_1(string format)
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace };
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("profile", "list", "--output", format);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot write the result to standard output: No space left on device.",
                "  Check that the program or file that receives the result is still there.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_completion_script_that_cannot_be_written_does_the_same()
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace };

        int exit = await cli.RunAsync("completion", "bash");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ Cannot write the completion script to standard output: No space left on device.", cli.StderrLines[0]);
    }

    /// <summary>For example <c>&gt; list.json 2&gt;&amp;1</c>.</summary>
    [Fact]
    public async Task The_exit_code_stays_when_the_message_cannot_be_written_either()
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace, StderrFailure = NoSpace };
        await cli.SeedSignedInAsync();

        Assert.Equal(ExitCodes.ServerError, await cli.RunAsync("profile", "list", "--json"));
    }

    [Fact]
    public void A_message_that_cannot_be_written_does_not_keep_the_result_back()
    {
        using StringWriter stdout = new();
        using RecordingWriter stderr = new() { Failure = NoSpace };
        OutputWriter output = new(ConsoleFactory.Create(stdout, colors: false), ConsoleFactory.Create(stderr, colors: false), OutputFormat.Json);

        output.Warning("The domain is switched off.");
        output.Success("Saved.");
        output.WriteObject(1);

        Assert.Equal("1\n", stdout.ToString());
    }

    private static IOException NoSpace() => new("No space left on device");
}
