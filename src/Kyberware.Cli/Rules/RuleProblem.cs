namespace Kyberware.Cli.Rules;

/// <summary>
/// One problem with a set of routing rules, located by a validator-style path and, when the rules
/// came from a file, by the line and column in that file.
/// </summary>
/// <param name="Path">
/// The location in the rules document with the API's wire names, for example <c>rules</c>,
/// <c>rules[2]</c>, <c>rules[0].then.store_url</c> or <c>rules[1].when.country[0]</c>; other paths,
/// such as <c>target_url</c>, come from server answers.
/// </param>
/// <param name="Message">The English sentence that explains the problem.</param>
/// <param name="Line">The 1-based line in the file, or <see langword="null"/> when unknown.</param>
/// <param name="Column">The 1-based column in the file, or <see langword="null"/> when unknown.</param>
/// <param name="Source">Where the problem comes from.</param>
internal sealed record RuleProblem(string Path, string Message, int? Line, int? Column, RuleProblemSource Source)
{
    /// <summary>Whether the problem stops the rules from being saved; only advice does not.</summary>
    public bool IsBlocking => Source != RuleProblemSource.Advice;
}
