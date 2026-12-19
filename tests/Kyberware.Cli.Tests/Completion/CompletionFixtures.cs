using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Completion;

/// <summary>The fixture profiles of the completion tests and helpers to read the completion answer.</summary>
internal static class CompletionFixtures
{
    /// <summary>The server of the fixture profile <c>staging</c>.</summary>
    public const string StagingServer = "https://staging.example.test";

    /// <summary>
    /// Writes the two fixture profiles into <c>config.json</c>, without keys: <c>default</c> (current) on
    /// <see cref="CliHarness.Server"/> and <c>staging</c> on <see cref="StagingServer"/>.
    /// </summary>
    public static async Task SeedProfilesAsync(CliHarness cli)
    {
        await cli.SeedProfileAsync("default", CliHarness.Server, withKey: false, current: true);
        await cli.SeedProfileAsync("staging", StagingServer, withKey: false, current: false);
    }

    /// <summary>Writes the harness's <c>config.json</c> with exactly this text, for example a corrupt one.</summary>
    public static void WriteConfig(CliHarness cli, string text)
    {
        Directory.CreateDirectory(cli.ConfigDirectory);
        File.WriteAllText(Path.Combine(cli.ConfigDirectory, ConfigStore.FileName), text);
    }

    /// <summary>The lines of a completion answer, split at <c>\n</c> only, without the empty piece after the last one.</summary>
    public static string[] AnswerLines(string stdout)
    {
        string[] lines = stdout.Split('\n');
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>The values of a completion answer: each line up to its tab.</summary>
    public static string[] AnswerValues(string stdout) =>
        AnswerLines(stdout).Select(line => line.Split('\t')[0]).ToArray();
}
