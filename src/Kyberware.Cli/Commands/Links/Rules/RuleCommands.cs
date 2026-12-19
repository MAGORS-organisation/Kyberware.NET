using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules</c>: the command group, and what its commands share: finding the link,
/// locating a rule, the position rules, the write with its error handling and the output of a saved
/// rule set.
/// </summary>
/// <remarks>
/// Every mutation sends the whole rule set (<c>routing_rules</c> replaces the stored set), computed from
/// the link as it was read, so it is a read-modify-write: <see cref="LinkUpdater"/> warns when the
/// version jumped, and retries once on a write conflict with the insertion, removal or move applied to
/// the rules read again.
/// </remarks>
internal static class RuleCommands
{
    /// <summary>The description of <c>kyberware links rules</c> in help.</summary>
    public const string Description = "Show and change the routing rules of a link.";

    /// <summary>Builds the <c>rules</c> command with its subcommands in help order.</summary>
    /// <param name="services">The services the commands run with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command rules = new("rules", Description);
        rules.Subcommands.Add(RuleShowCommand.Create(services));
        rules.Subcommands.Add(RuleEditCommand.Create(services));
        rules.Subcommands.Add(RuleAddCommand.Create(services));
        rules.Subcommands.Add(RuleRemoveCommand.Create(services));
        rules.Subcommands.Add(RuleMoveCommand.Create(services));
        return rules;
    }

    /// <summary>
    /// Resolves the profile (a credential is required), creates the API client and finds the link the
    /// <c>&lt;link&gt;</c> argument names.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>
    /// The API client, the resolved link and the reference hints repeat
    /// (<see cref="LinkDisplay.HintReference(ResolvedLink)"/>).
    /// </returns>
    /// <exception cref="CliException">The profile cannot be used or the link cannot be found.</exception>
    public static async Task<(KyberwareApiClient Api, ResolvedLink Resolved, string Reference)> ResolveAsync(
        CliContext context,
        string? reference,
        string? domain,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        LinkResolver resolver = new(api, new DomainResolver(api));
        ResolvedLink resolved = await resolver.ResolveAsync(reference ?? string.Empty, domain, cancellationToken);
        return (api, resolved, LinkDisplay.HintReference(resolved));
    }

    /// <summary>The hint of every unknown rule: <c>`kyberware links rules show &lt;ref&gt;` lists the ids.</c></summary>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The hint.</returns>
    public static string ShowHint(string reference) => "`kyberware links rules show " + reference + "` lists the ids.";

    /// <summary>The failure for a rule id the link does not have.</summary>
    /// <param name="id">The id as given.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException NoRuleWithId(string id, string reference) =>
        new("The link has no rule with the id " + id + ".", ExitCodes.NotFound, ShowHint(reference));

    /// <summary>The failure for two options that exclude each other.</summary>
    /// <param name="first">The first option, without its dashes.</param>
    /// <param name="second">The second option, without its dashes.</param>
    /// <returns><c>Use either --&lt;a&gt; or --&lt;b&gt;, not both.</c> with exit code <see cref="ExitCodes.Usage"/>.</returns>
    public static CliException Exclusive(string first, string second) =>
        new("Use either --" + first + " or --" + second + ", not both.", ExitCodes.Usage);

    /// <summary>The failure for a target position after the default rule.</summary>
    /// <param name="position">The 1-based position the rule would take.</param>
    /// <param name="max">The last position before the default rule.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    public static CliException AfterDefault(int position, int max) =>
        new(
            "Position " + Number(position) + " is after the default rule, which must stay last. Use a position from 1 to "
                + Number(max) + ".",
            ExitCodes.Usage);

    /// <summary>The failure for a position below 1.</summary>
    /// <param name="position">The position as given.</param>
    /// <param name="max">The last position before the default rule.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    public static CliException NotAPosition(int position, int max) =>
        new(
            "Position " + Number(position) + " is not a rule position. Use a position from 1 to " + Number(max) + ".",
            ExitCodes.Usage);

    /// <summary>The index of the default rule, the rule without <c>when</c>.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The index of the last rule without a condition, or -1 when there is none.</returns>
    public static int DefaultRuleIndex(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        for (int i = rules.Count - 1; i >= 0; i--)
        {
            if (rules[i].When is null)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The index of a rule by its id, compared exactly (ordinal, case-sensitive).</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="id">The id.</param>
    /// <returns>The index, or -1 when no rule has the id.</returns>
    public static int IndexOf(IReadOnlyList<RoutingRule> rules, string id)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(id);

        for (int i = 0; i < rules.Count; i++)
        {
            if (string.Equals(rules[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Checks a changed rule set with the server's own validation only (no lint), as the server will
    /// when it receives it.
    /// </summary>
    /// <param name="rules">The rules to send.</param>
    /// <exception cref="CliException">
    /// <c>The rules would not be valid after this change:</c> followed by the problems (exit code
    /// <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static void EnsureValid(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<RuleProblem> blocking = Blocking(RulesValidator.Validate(rules, static _ => false, null));
        if (blocking.Count > 0)
        {
            throw Invalid("The rules would not be valid after this change:", blocking, rules, null, null);
        }
    }

    /// <summary>The problems that stop rules from being saved: every one but advice.</summary>
    /// <param name="problems">The problems.</param>
    /// <returns>The blocking problems, in their order.</returns>
    public static List<RuleProblem> Blocking(IEnumerable<RuleProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        return [.. problems.Where(problem => problem.IsBlocking)];
    }

    /// <summary>Prints the advice among problems as warnings; advice never stops a save.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="problems">The problems, of which only <see cref="RuleProblemSource.Advice"/> entries are printed.</param>
    /// <param name="rules">The rules, for their ids.</param>
    public static void PrintAdvice(CliContext context, IEnumerable<RuleProblem> problems, IReadOnlyList<RoutingRule>? rules)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(problems);

        foreach (RuleProblem advice in problems.Where(problem => !problem.IsBlocking))
        {
            context.Output.Warning(RuleProblemFormatter.Format(advice, rules));
        }
    }

    /// <summary>The failure that lists rule problems, one formatted problem per line under an introduction.</summary>
    /// <param name="introduction">The first line, for example <c>The rule is not valid:</c>.</param>
    /// <param name="problems">The problems.</param>
    /// <param name="rules">The rules, for their ids, or <see langword="null"/> when they could not be read.</param>
    /// <param name="hint">The hint, or <see langword="null"/>.</param>
    /// <param name="cause">The server's refusal the problems come from, or <see langword="null"/>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException Invalid(
        string introduction,
        IReadOnlyList<RuleProblem> problems,
        IReadOnlyList<RoutingRule>? rules,
        string? hint,
        Exception? cause)
    {
        ArgumentNullException.ThrowIfNull(introduction);
        ArgumentNullException.ThrowIfNull(problems);

        IEnumerable<string> lines = RuleProblemFormatter.Sort(problems).Select(problem => RuleProblemFormatter.Format(problem, rules));
        return new CliException(introduction + "\n" + string.Join('\n', lines), ExitCodes.InvalidData, hint, cause);
    }

    /// <summary>
    /// Sends the rules of a mutation (<c>add</c>, <c>remove</c>, <c>move</c>): a read-modify-write that is
    /// retried once on a write conflict with the body rebuilt from the link read again.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="current">The link as resolved.</param>
    /// <param name="build">Builds the body from a link; it may throw a <see cref="CliException"/>.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link before and after.</returns>
    /// <exception cref="CliException">
    /// The link is quarantined, or the server refused the link's stored target or expired URL, which it
    /// checks again whenever rules are sent (exit code <see cref="ExitCodes.InvalidData"/>, with the
    /// command that fixes it).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the write for another reason.</exception>
    public static async Task<LinkUpdate> PatchAsync(
        CliContext context,
        KyberwareApiClient api,
        LinkResponse current,
        Func<LinkResponse, UpdateLinkRequest> build,
        string reference,
        CancellationToken cancellationToken)
    {
        try
        {
            return await LinkUpdater.PatchAsync(
                context,
                api,
                current,
                build,
                readModifyWrite: true,
                retryOnConflict: true,
                reference,
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ServerRuleErrors.TargetHint(ex, reference) is not null)
        {
            throw TargetRefused(ex, reference);
        }
    }

    /// <summary>
    /// The failure for a refused stored target or expired URL: the translated message with the command
    /// that changes the URL as its hint.
    /// </summary>
    /// <param name="exception">The refusal, an <c>unsafe-target</c> answer.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException TargetRefused(KyberwareApiException exception, string reference)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(reference);

        CliError error = ProblemTranslator.Translate(exception);
        return new CliException(error.Message, ExitCodes.InvalidData, ServerRuleErrors.TargetHint(exception, reference), exception);
    }

    /// <summary>Writes a link as the document of the machine formats (JSON, YAML, CSV); a table shows nothing.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="link">The link.</param>
    public static void WriteLink(CliContext context, LinkResponse link)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(link);

        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(link);
        }
    }

    /// <summary>
    /// Reports a rule set saved by <c>links rules edit</c>: the success line, one line per change and the
    /// <c>links test</c> command that shows the first added or changed rule at work.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="update">The link before and after the write.</param>
    /// <param name="reference">The reference hints repeat.</param>
    public static void ReportSaved(CliContext context, LinkUpdate update, string reference)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(reference);

        LinkResponse after = update.After;
        context.Output.Success(
            "Routing rules of " + LinkDisplay.ShortLink(after) + " saved, now version " + Number(after.Version) + ".");
        foreach (string line in RuleDiff.Describe(update.Before.RoutingRules, after.RoutingRules))
        {
            context.Output.Info(line);
        }

        string test = RuleTestHint.For(FirstChanged(update.Before.RoutingRules, after.RoutingRules), reference);
        context.Output.Info("Check them: `" + test + "`");
        WriteLink(context, after);
    }

    /// <summary>The first rule of the new set that was added or changed, matched by id.</summary>
    /// <param name="before">The rules before.</param>
    /// <param name="after">The rules after.</param>
    /// <returns>The rule, or <see langword="null"/> when rules were only removed or reordered.</returns>
    public static RoutingRule? FirstChanged(IReadOnlyList<RoutingRule> before, IReadOnlyList<RoutingRule> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        foreach (RoutingRule rule in after)
        {
            int index = IndexOf(before, rule.Id ?? string.Empty);
            if (index < 0 || !RuleEquality.SameRule(before[index], rule))
            {
                return rule;
            }
        }

        return null;
    }

    /// <summary>A whole number as text, for messages.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The number in invariant digits.</returns>
    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
