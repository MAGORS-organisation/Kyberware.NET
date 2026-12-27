using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules remove &lt;link&gt; [&lt;rule-id&gt;]</c>: removes one rule, named by its id or
/// its position, after a yes/no question (the rule can be added again, so typing its name is not asked).
/// </summary>
internal static class RuleRemoveCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Remove a routing rule from a link. Asks first unless --yes is given.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> link = LinkOptionFactory.LinkArgument();
        Argument<string?> ruleId = new("rule-id")
        {
            Description = "The id of the rule to remove, as `kyberware links rules show` lists it. Or name the rule with --position.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Option<string?> domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);
        Option<int?> position = new("--position")
        {
            Description = "The position of the rule to remove, counted from 1, instead of its id.",
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> note = LinkOptionFactory.Note();
        note.Description = "A note stored with this change in the link's version history. Default: Rule \"<id>\" removed through the CLI.";

        Command remove = new("remove", Description);
        remove.Arguments.Add(link);
        remove.Arguments.Add(ruleId);
        remove.Options.Add(domain);
        remove.Options.Add(position);
        remove.Options.Add(note);
        remove.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(link);
            string? id = parse.GetValue(ruleId);
            string? domainValue = parse.GetValue(domain);
            int? positionValue = parse.GetValue(position);
            string? noteValue = parse.GetValue(note);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, reference, id, domainValue, positionValue, noteValue, token),
                cancellationToken);
        });
        return remove;
    }

    /// <summary>Removes the rule.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="ruleId">The <c>&lt;rule-id&gt;</c> argument, or <see langword="null"/>.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="position">The value of <c>--position</c>, or <see langword="null"/>.</param>
    /// <param name="note">The value of <c>--note</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        string? reference,
        string? ruleId,
        string? domain,
        int? position,
        string? note,
        CancellationToken cancellationToken)
    {
        if ((ruleId is null) == (position is null))
        {
            throw new CliException("Name the rule by its id or with --position.", ExitCodes.Usage);
        }

        (KyberwareApiClient api, ResolvedLink resolved, string hintReference) =
            await RuleCommands.ResolveAsync(context, reference, domain, cancellationToken);
        LinkResponse link = resolved.Link;
        LinkGuards.EnsureWritable(link);

        IReadOnlyList<RoutingRule> rules = link.RoutingRules;
        int index = Locate(rules, ruleId, position, hintReference);
        RoutingRule rule = rules[index];
        if (rule.When is null)
        {
            throw DefaultRule(hintReference);
        }

        string id = rule.Id;
        string shortLink = LinkDisplay.ShortLink(link);
        bool confirmed = await Confirmation.ConfirmAsync(
            context,
            "Remove rule \"" + id + "\" (rule " + RuleCommands.Number(index + 1) + " of " + RuleCommands.Number(rules.Count) + ") from "
                + shortLink + "?",
            "Removing rule \"" + id + "\" from " + shortLink,
            "remove",
            cancellationToken);
        if (!confirmed)
        {
            context.Output.Info("Rule \"" + id + "\" was kept.");
            RuleCommands.WriteLink(context, link);
            return ExitCodes.Success;
        }

        LinkUpdate update = await RuleCommands.PatchAsync(
            context,
            api,
            link,
            current => new UpdateLinkRequest
            {
                RoutingRules = Change.To<IReadOnlyList<RoutingRule>?>(Remove(current.RoutingRules, id, hintReference)),
                ChangeNote = string.IsNullOrWhiteSpace(note) ? "Rule \"" + id + "\" removed through the CLI." : note.Trim(),
            },
            hintReference,
            cancellationToken);

        context.Output.Success("Rule \"" + id + "\" removed, now version " + RuleCommands.Number(update.After.Version) + ".");
        RuleCommands.WriteLink(context, update.After);
        return ExitCodes.Success;
    }

    /// <summary>Finds the rule an id or a position names.</summary>
    /// <param name="rules">The link's rules.</param>
    /// <param name="ruleId">The id, exact and case-sensitive, or <see langword="null"/>.</param>
    /// <param name="position">The 1-based position, or <see langword="null"/>.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The 0-based index of the rule.</returns>
    /// <exception cref="CliException">No rule has the id or the position (exit code <see cref="ExitCodes.NotFound"/>).</exception>
    internal static int Locate(IReadOnlyList<RoutingRule> rules, string? ruleId, int? position, string reference)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(reference);

        if (ruleId is not null)
        {
            int index = RuleCommands.IndexOf(rules, ruleId);
            return index >= 0 ? index : throw RuleCommands.NoRuleWithId(ruleId, reference);
        }

        int number = position ?? 0;
        if (number < 1 || number > rules.Count)
        {
            throw new CliException(
                "The link has no rule " + RuleCommands.Number(number) + "; it has " + RuleCommands.Number(rules.Count) + ".",
                ExitCodes.NotFound,
                RuleCommands.ShowHint(reference));
        }

        return number - 1;
    }

    /// <summary>The rules without the rule of an id, checked with the server's validation.</summary>
    /// <param name="rules">The link's rules, read anew after a write conflict.</param>
    /// <param name="id">The id of the rule to remove.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The remaining rules.</returns>
    /// <exception cref="CliException">The rule is gone or became the default rule, or the rest is not valid.</exception>
    private static List<RoutingRule> Remove(IReadOnlyList<RoutingRule> rules, string id, string reference)
    {
        int index = RuleCommands.IndexOf(rules, id);
        if (index < 0)
        {
            throw RuleCommands.NoRuleWithId(id, reference);
        }

        if (rules[index].When is null)
        {
            throw DefaultRule(reference);
        }

        List<RoutingRule> remaining = [.. rules];
        remaining.RemoveAt(index);
        RuleCommands.EnsureValid(remaining);
        return remaining;
    }

    /// <summary>The failure for the default rule, which cannot be removed.</summary>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliException DefaultRule(string reference) =>
        new(
            "The default rule cannot be removed: every link needs one. Change it with `kyberware links rules edit " + reference + "`.",
            ExitCodes.Usage);
}
