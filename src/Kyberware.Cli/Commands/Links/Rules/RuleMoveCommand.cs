using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules move &lt;link&gt; &lt;rule-id&gt;</c>: moves one rule to another position, named
/// with <c>--position</c>, <c>--before</c> or <c>--after</c> as in <c>links rules add</c>. The default
/// rule stays last.
/// </summary>
internal static class RuleMoveCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Move a routing rule to another position.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> link = LinkOptionFactory.LinkArgument();
        Argument<string?> ruleId = new("rule-id")
        {
            Description = "The id of the rule to move, as `kyberware links rules show` lists it.",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);
        Option<int?> position = new("--position")
        {
            Description = "Move the rule to this position, counted from 1.",
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> before = new("--before")
        {
            Description = "Move the rule right before the rule with this id.",
            HelpName = "id",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> after = new("--after")
        {
            Description = "Move the rule right after the rule with this id.",
            HelpName = "id",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> note = LinkOptionFactory.Note();
        note.Description = "A note stored with this change in the link's version history. Default: Rule \"<id>\" moved through the CLI.";

        Command move = new("move", Description);
        move.Arguments.Add(link);
        move.Arguments.Add(ruleId);
        move.Options.Add(domain);
        move.Options.Add(position);
        move.Options.Add(before);
        move.Options.Add(after);
        move.Options.Add(note);
        move.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(link);
            string id = parse.GetValue(ruleId) ?? string.Empty;
            string? domainValue = parse.GetValue(domain);
            (int? Position, string? Before, string? After) place =
                (parse.GetValue(position), Blank(parse.GetValue(before)), Blank(parse.GetValue(after)));
            string? noteValue = parse.GetValue(note);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, reference, id, domainValue, place, noteValue, token),
                cancellationToken);
        });
        return move;
    }

    /// <summary>
    /// The index a rule takes when it is moved: the rule is taken out, and put back at the place
    /// <c>--position</c>, <c>--before</c> or <c>--after</c> names, which must be before the default rule.
    /// </summary>
    /// <param name="rules">The link's rules.</param>
    /// <param name="current">The 0-based index of the rule to move, which is not the default rule.</param>
    /// <param name="place">The values of <c>--position</c>, <c>--before</c> and <c>--after</c>; exactly one is set.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The 0-based index of the rule after the move; <paramref name="current"/> when it stays where it is.</returns>
    /// <exception cref="CliException">
    /// The place is after the default rule or below 1 (exit code <see cref="ExitCodes.Usage"/>), or
    /// <c>--before</c>/<c>--after</c> names no rule (exit code <see cref="ExitCodes.NotFound"/>).
    /// </exception>
    internal static int TargetIndex(
        IReadOnlyList<RoutingRule> rules,
        int current,
        (int? Position, string? Before, string? After) place,
        string reference)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(reference);

        string id = rules[current].Id;
        List<RoutingRule> others = [.. rules];
        others.RemoveAt(current);
        int defaultIndex = RuleCommands.DefaultRuleIndex(others);
        int max = (defaultIndex >= 0 ? defaultIndex : others.Count) + 1;

        if (place.Position is int position)
        {
            if (position < 1)
            {
                throw RuleCommands.NotAPosition(position, max);
            }

            if (position > max)
            {
                throw RuleCommands.AfterDefault(position, max);
            }

            return position - 1;
        }

        string target = place.Before ?? place.After ?? throw new ArgumentException("No place was given.", nameof(place));
        if (string.Equals(target, id, StringComparison.Ordinal))
        {
            // Before or after itself: the rule stays where it is.
            return current;
        }

        int index = RuleCommands.IndexOf(others, target);
        if (index < 0)
        {
            throw RuleCommands.NoRuleWithId(target, reference);
        }

        if (place.Before is not null)
        {
            return index;
        }

        if (index + 2 > max)
        {
            throw RuleCommands.AfterDefault(index + 2, max);
        }

        return index + 1;
    }

    /// <summary>Moves the rule.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="id">The <c>&lt;rule-id&gt;</c> argument.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="place">The values of <c>--position</c>, <c>--before</c> and <c>--after</c>.</param>
    /// <param name="note">The value of <c>--note</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        string? reference,
        string id,
        string? domain,
        (int? Position, string? Before, string? After) place,
        string? note,
        CancellationToken cancellationToken)
    {
        RuleAddCommand.CheckExclusive(place.Position, place.Before, place.After);
        if (place.Position is null && place.Before is null && place.After is null)
        {
            throw new CliException("Name the new place of the rule with --position, --before or --after.", ExitCodes.Usage);
        }

        (KyberwareApiClient api, ResolvedLink resolved, string hintReference) =
            await RuleCommands.ResolveAsync(context, reference, domain, cancellationToken);
        LinkResponse link = resolved.Link;
        (int fromIndex, int toIndex) = Plan(link.RoutingRules, id, place, hintReference);
        if (fromIndex == toIndex)
        {
            context.Output.Info("Rule \"" + id + "\" is already rule " + RuleCommands.Number(fromIndex + 1) + ".");
            RuleCommands.WriteLink(context, link);
            return ExitCodes.Success;
        }

        int moved = toIndex;
        LinkUpdate update = await RuleCommands.PatchAsync(
            context,
            api,
            link,
            current =>
            {
                (int start, int end) = Plan(current.RoutingRules, id, place, hintReference);
                List<RoutingRule> rules = [.. current.RoutingRules];
                RoutingRule rule = rules[start];
                rules.RemoveAt(start);
                rules.Insert(end, rule);
                RuleCommands.EnsureValid(rules);
                moved = end;
                return new UpdateLinkRequest
                {
                    RoutingRules = Change.To<IReadOnlyList<RoutingRule>?>(rules),
                    ChangeNote = string.IsNullOrWhiteSpace(note) ? "Rule \"" + id + "\" moved through the CLI." : note.Trim(),
                };
            },
            hintReference,
            cancellationToken);

        int savedIndex = RuleCommands.IndexOf(update.After.RoutingRules, id);
        context.Output.Success(
            "Rule \"" + id + "\" moved to position " + RuleCommands.Number((savedIndex >= 0 ? savedIndex : moved) + 1) + ", now version "
                + RuleCommands.Number(update.After.Version) + ".");
        RuleCommands.WriteLink(context, update.After);
        return ExitCodes.Success;
    }

    /// <summary>Finds the rule to move and the index it moves to.</summary>
    /// <param name="rules">The link's rules.</param>
    /// <param name="id">The id of the rule to move.</param>
    /// <param name="place">The values of <c>--position</c>, <c>--before</c> and <c>--after</c>.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The 0-based index of the rule now and after the move.</returns>
    /// <exception cref="CliException">
    /// No rule has the id (exit code <see cref="ExitCodes.NotFound"/>), the rule is the default rule, or
    /// the place is not before the default rule (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    private static (int From, int To) Plan(
        IReadOnlyList<RoutingRule> rules,
        string id,
        (int? Position, string? Before, string? After) place,
        string reference)
    {
        int current = RuleCommands.IndexOf(rules, id);
        if (current < 0)
        {
            throw RuleCommands.NoRuleWithId(id, reference);
        }

        if (rules[current].When is null)
        {
            throw new CliException("The default rule stays last and cannot be moved.", ExitCodes.Usage);
        }

        return (current, TargetIndex(rules, current, place, reference));
    }

    /// <summary>A text value, trimmed, or <see langword="null"/> when it is absent or blank.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value or <see langword="null"/>.</returns>
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
