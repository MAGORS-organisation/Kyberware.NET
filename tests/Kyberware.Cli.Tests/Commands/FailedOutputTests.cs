using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Stats;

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

    /// <summary>For example <c>--verbose &gt; list.json 2&gt;&amp;1</c>.</summary>
    [Fact]
    public async Task The_exit_code_stays_when_the_message_cannot_be_written_either()
    {
        using CliHarness cli = new() { StdoutFailure = NoSpace, StderrFailure = NoSpace };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject());

        Assert.Equal(ExitCodes.ServerError, await cli.RunAsync("keys", "list", "--json", "--verbose"));
    }

    [Fact]
    public void A_message_that_cannot_be_written_does_not_keep_the_result_back()
    {
        using CliHarness cli = new() { StderrFailure = NoSpace };
        CliContext context = cli.CreateContext("profile", "list", "--json");

        context.WriteVerbose("GET /api/v1/links");
        context.Output.Warning("The domain is switched off.");
        context.Output.Success("Saved.");
        SignInWriter.For(context).Info("Open this address in a browser.");
        context.Output.WriteObject(1);

        Assert.Equal("1\n", cli.Stdout);
    }

    /// <summary>With <c>-o -</c>, the notices of a download go to standard error.</summary>
    [Fact]
    public async Task A_notice_that_cannot_be_written_does_not_stop_a_download()
    {
        byte[] body = "bucket,clicks,installs,conversions\r\n"u8.ToArray();
        using CliHarness cli = StatsFixtures.Harness();
        cli.StderrFailure = NoSpace;
        await cli.SeedSignedInAsync();
        cli.AnswerDownload(StatsFixtures.ExportPath, body, "text/csv; charset=utf-8");

        int exit = await cli.RunAsync("stats", "export", "--last", "90d", "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(body, cli.StdoutBytes.ToArray());
    }

    private static IOException NoSpace() => new("No space left on device");
}
