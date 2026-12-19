namespace Kyberware.Cli.Completion;

/// <summary>What the completion engine answers for one command line.</summary>
/// <param name="Candidates">The candidates, in the order the shell should show them.</param>
/// <param name="Files">
/// Whether the shell should complete file names: set only when the value being completed is a file path and the
/// engine has no candidate for it.
/// </param>
internal sealed record CompletionAnswer(IReadOnlyList<CompletionCandidate> Candidates, bool Files)
{
    /// <summary>No candidate and no file names.</summary>
    public static CompletionAnswer None { get; } = new([], Files: false);
}
