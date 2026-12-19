using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Reads the rules of a <c>--rules-file</c> (<c>links create</c>, <c>links templates create</c> and
/// <c>edit</c>): the YAML or JSON document is read and checked with the lint on every rule, and any
/// blocking problem stops the command.
/// </summary>
/// <remarks>
/// The text comes from the caller (<c>LocalFiles.ReadTextAsync</c>), which handles standard input,
/// encodings and file errors.
/// </remarks>
internal static class RulesFile
{
    /// <summary>The message for a file without rules where rules are needed.</summary>
    public const string EmptyMessage =
        "The rules file holds no rules. Leave out --rules-file to get one web rule to the target URL.";

    /// <summary>Reads and checks the rules of a file.</summary>
    /// <param name="text">The text of the file.</param>
    /// <param name="displayName">The file as the user named it, for the message.</param>
    /// <param name="allowEmpty">
    /// Whether an empty file or an empty list is accepted as no rules, as for a template.
    /// </param>
    /// <returns>The rules and the advice to print as warnings.</returns>
    /// <exception cref="CliException">
    /// Exit 5 with <c>The rules in &lt;file&gt; are not valid:</c> followed by one formatted problem
    /// per line; exit 5 with <see cref="EmptyMessage"/> for no rules when they are not allowed.
    /// </exception>
    public static RulesFileResult ParseOrThrow(string text, string displayName, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(displayName);

        RulesParseResult parsed = RulesYaml.Read(text);
        if (parsed.Problems.Count > 0)
        {
            throw Invalid(displayName, parsed.Problems, null);
        }

        IReadOnlyList<RoutingRule> rules = parsed.Rules ?? [];
        if (rules.Count == 0)
        {
            return allowEmpty
                ? new RulesFileResult([], [])
                : throw new CliException(EmptyMessage, ExitCodes.InvalidData);
        }

        IReadOnlyList<RuleProblem> problems = RulesValidator.Validate(rules, null, parsed.SourceMap, allowEmpty);
        List<RuleProblem> blocking = [.. problems.Where(problem => problem.IsBlocking)];
        if (blocking.Count > 0)
        {
            throw Invalid(displayName, blocking, rules);
        }

        return new RulesFileResult(rules, [.. problems.Where(problem => !problem.IsBlocking)]);
    }

    /// <summary>The error that lists the problems of a file.</summary>
    /// <param name="displayName">The file as the user named it.</param>
    /// <param name="problems">The blocking problems.</param>
    /// <param name="rules">The rules, for their ids, or <see langword="null"/> when they could not be read.</param>
    /// <returns>The exception.</returns>
    private static CliException Invalid(string displayName, IReadOnlyList<RuleProblem> problems, IReadOnlyList<RoutingRule>? rules)
    {
        IEnumerable<string> lines = RuleProblemFormatter.Sort(problems).Select(problem => RuleProblemFormatter.Format(problem, rules));
        return new CliException(
            "The rules in " + displayName + " are not valid:\n" + string.Join('\n', lines),
            ExitCodes.InvalidData);
    }
}
