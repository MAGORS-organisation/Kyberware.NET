namespace Kyberware.Cli.Tests.Completion;

/// <summary>
/// Runs <see cref="ShellSmokeTests"/> on their own, after the parallel tests. Each test starts a shell that completes
/// several times through the CLI apphost, and next to thousands of parallel tests on a busy runner one such shell can
/// take longer than <see cref="ShellRun.Timeout"/> without hanging.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ShellSmokeRunsAlone
{
    /// <summary>The name of the collection.</summary>
    public const string Name = "Shell smoke tests";
}
