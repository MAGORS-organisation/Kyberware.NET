using Kyberware.Cli.Output;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>One sentence of the simulator's trace, read by <see cref="TraceParser"/>.</summary>
/// <param name="RuleNumber">The 1-based number of the rule the sentence is about, or <see langword="null"/> for a note.</param>
/// <param name="RuleId">The id of that rule, or <see langword="null"/> for a note.</param>
/// <param name="Result">
/// What happened to the rule: <see cref="Matched"/>, <see cref="NoMatch"/>, <see cref="Skipped"/>, or
/// <see cref="Note"/> for a sentence about no single rule.
/// </param>
/// <param name="Reason">Why, in the server's words; the whole sentence for a note.</param>
internal sealed record TraceRow(int? RuleNumber, string? RuleId, string Result, string Reason)
{
    /// <summary>The rule matched the client.</summary>
    public const string Matched = "matched";

    /// <summary>The rule was evaluated and did not match.</summary>
    public const string NoMatch = "no_match";

    /// <summary>The rule was not evaluated because an earlier rule had matched.</summary>
    public const string Skipped = "skipped";

    /// <summary>A sentence about no single rule.</summary>
    public const string Note = "note";

    /// <summary>The text of the result column of a table: <c>✓ matched</c>, <c>✗ no match</c>, <c>· skipped</c> or <c>·</c>.</summary>
    /// <returns>The symbol and its word.</returns>
    public string DescribeResult() => Result switch
    {
        Matched => StatusSymbols.Success + " matched",
        NoMatch => StatusSymbols.Error + " no match",
        Skipped => StatusSymbols.Info + " skipped",
        _ => StatusSymbols.Info,
    };
}
