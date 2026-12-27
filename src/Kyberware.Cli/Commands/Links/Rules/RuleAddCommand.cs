using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules add &lt;link&gt;</c>: adds one rule built from options, by default right
/// before the default rule.
/// </summary>
/// <remarks>
/// <para>
/// Condition values are checked while the options are read, with the wording of <c>links test</c>, so
/// the lint only looks at the new rule. The id is made from the conditions unless <c>--id</c> names it.
/// </para>
/// <para>
/// An <c>app-or-store</c> or <c>store-only</c> rule needs a store URL: <c>--store-url</c>, the store page
/// of the app <c>--app</c> names, or, for a rule of exactly one platform, the store page of the only
/// registered app of that platform.
/// </para>
/// </remarks>
internal static class RuleAddCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Add a routing rule to a link.";

    /// <summary>The message of <c>--from</c> and <c>--to</c> without an offset, after the option name.</summary>
    private const string TimeMessage =
        " needs the time with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> link = LinkOptionFactory.LinkArgument();
        Option<string?> domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);
        Option<string?> id = TextOption("--id", "id", "The id of the new rule. Default: made from its conditions, for example android-sk-cz.");
        Option<string[]> platform = ListOption("--platform", "list", "Match these platforms: ios, android, desktop, other or unknown.");
        Option<string[]> country = ListOption("--country", "list", "Match these countries, as two-letter codes such as SK or SK,CZ.");
        Option<string[]> region = ListOption(
            "--region",
            "list",
            "Match these regions, as ISO 3166-2 subdivision codes without the country, such as BL or BL,KI.");
        Option<string[]> language = ListOption("--language", "list", "Match these languages, for example en or sk.", "--lang");
        Option<string[]> channel = ListOption("--channel", "list", "Match these channels, for example browser or in_app_ig.");
        Option<string[]> osVersion = ListOption("--os-version", "bounds", "Match these OS versions, for example >=17 or >=17,<18.2.", "--os");
        Option<string[]> appVersion = ListOption(
            "--app-version",
            "bounds",
            "Match these app versions, for example >=2.1. Matches only requests from the SDK or carrying KyberwareSdk/<version>.");
        Option<string?> fromOption = TextOption("--from", "time", "Match from this time on, with its UTC offset, for example 2026-12-24T18:00:00Z. A date alone means 00:00 UTC.");
        Option<string?> toOption = TextOption("--to", "time", "Match until this time, with its UTC offset, for example 2026-12-31T23:00:00Z. A date alone means 00:00 UTC.");
        Option<string[]> hours = ListOption("--hours", "list", "Match these hours of the day in UTC, for example 9-17 or 8,12,18.");
        Option<string[]> days = ListOption("--days", "list", "Match these days of the week in UTC, for example mon-fri or sat,sun.");
        Option<string[]> ab = ListOption("--ab", "variant=percent", "An A/B variant and its share of the clients, for example B=30. Repeat the option for more variants.");
        Option<string?> then = TextOption("--then", "action", "What the rule does: web, app-or-store, store-only, app-only or block.");
        then.Required = true;
        Option<string?> url = TextOption("--url", "url", "The web address a web rule sends clients to.");
        Option<string?> storeUrl = TextOption("--store-url", "url", "The store page of an app-or-store or store-only rule. Excludes --app.");
        Option<string?> app = TextOption("--app", "app", "Take the store page from a registered app: its bundle id, ios:<bundle id>, android:<bundle id> or its id. Excludes --store-url.");
        Option<string?> deeplinkPath = LinkOptionFactory.DeeplinkPath();
        deeplinkPath.Description = "The path handed to the app, for example /product/123.";
        Option<string?> interstitial = TextOption("--interstitial", "auto|always|never", "Whether the page that offers to open the app is shown. Default: auto.");
        Option<string?> referrer = TextOption("--referrer-template", "template", "The install referrer passed to the store.");
        Option<int?> position = new("--position")
        {
            Description = "Insert the rule at this position, counted from 1. Default: right before the default rule.",
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> before = TextOption("--before", "id", "Insert the rule right before the rule with this id.");
        Option<string?> after = TextOption("--after", "id", "Insert the rule right after the rule with this id.");
        Option<string?> note = LinkOptionFactory.Note();
        note.Description = "A note stored with this change in the link's version history. Default: Rule \"<id>\" added through the CLI.";

        Command add = new("add", Description);
        add.Arguments.Add(link);
        Option[] options =
        [
            domain, id, platform, country, region, language, channel, osVersion, appVersion, fromOption, toOption, hours, days, ab, then,
            url, storeUrl, app, deeplinkPath, interstitial, referrer, position, before, after, note,
        ];
        foreach (Option option in options)
        {
            add.Options.Add(option);
        }

        add.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                async token =>
                {
                    int? positionValue = parse.GetValue(position);
                    string? beforeValue = Blank(parse.GetValue(before));
                    string? afterValue = Blank(parse.GetValue(after));
                    string? storeUrlValue = Blank(parse.GetValue(storeUrl));
                    string? appValue = Blank(parse.GetValue(app));
                    CheckExclusive(positionValue, beforeValue, afterValue);
                    if (storeUrlValue is not null && appValue is not null)
                    {
                        throw RuleCommands.Exclusive("store-url", "app");
                    }

                    RoutingActionKind action = RuleConditionParsers.ParseAction(parse.GetValue(then) ?? string.Empty);
                    string? interstitialValue = parse.GetValue(interstitial);
                    InterstitialMode mode = interstitialValue is null
                        ? InterstitialMode.Auto
                        : RuleConditionParsers.ParseInterstitial(interstitialValue);

                    RuleCondition when = new()
                    {
                        Platform = ParseList(Values(parse, platform), RuleConditionParsers.ParsePlatforms),
                        OsVersion = Given(Values(parse, osVersion)) ? RuleConditionParsers.ParseBounds("--os-version", Values(parse, osVersion)) : null,
                        AppVersion = Given(Values(parse, appVersion)) ? RuleConditionParsers.ParseBounds("--app-version", Values(parse, appVersion)) : null,
                        Country = ParseList(Values(parse, country), RuleConditionParsers.ParseCountries),
                        Region = ParseList(Values(parse, region), RuleConditionParsers.ParseRegions),
                        Language = ParseList(Values(parse, language), RuleConditionParsers.ParseLanguages),
                        Channel = ParseList(Values(parse, channel), RuleConditionParsers.ParseChannels),
                        TimeWindow = ReadTimeWindow(parse.GetValue(fromOption), parse.GetValue(toOption), Values(parse, hours), Values(parse, days)),
                        Ab = Given(Values(parse, ab)) ? RuleConditionParsers.ParseAb(Values(parse, ab)) : null,
                    };

                    RuleAction ruleAction = new()
                    {
                        Action = action,
                        Url = Blank(parse.GetValue(url)),
                        StoreUrl = storeUrlValue,
                        DeeplinkPath = Blank(parse.GetValue(deeplinkPath)),
                        ReferrerTemplate = Blank(parse.GetValue(referrer)),
                        Interstitial = mode,
                    };

                    return await AddAsync(
                        context,
                        parse.GetValue(link),
                        parse.GetValue(domain),
                        Blank(parse.GetValue(id)),
                        when,
                        ruleAction,
                        appValue,
                        (positionValue, beforeValue, afterValue),
                        Blank(parse.GetValue(note)),
                        token);
                },
                cancellationToken);
        });
        return add;
    }

    /// <summary>Resolves the link, completes the rule and sends the rules with it inserted.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="id">The value of <c>--id</c>, or <see langword="null"/> to generate the id.</param>
    /// <param name="when">The condition built from the options.</param>
    /// <param name="then">The action built from the options, perhaps without its store URL yet.</param>
    /// <param name="app">The value of <c>--app</c>, or <see langword="null"/>.</param>
    /// <param name="place">The values of <c>--position</c>, <c>--before</c> and <c>--after</c>; at most one is set.</param>
    /// <param name="note">The value of <c>--note</c>, or <see langword="null"/> for the default note.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> AddAsync(
        CliContext context,
        string? reference,
        string? domain,
        string? id,
        RuleCondition when,
        RuleAction then,
        string? app,
        (int? Position, string? Before, string? After) place,
        string? note,
        CancellationToken cancellationToken)
    {
        (KyberwareApiClient api, ResolvedLink resolved, string hintReference) =
            await RuleCommands.ResolveAsync(context, reference, domain, cancellationToken);
        LinkResponse link = resolved.Link;
        if (!HasCondition(when))
        {
            throw new CliException(
                "A rule without conditions is the default rule, and the link already has one. Change the default rule with `kyberware links rules edit "
                    + hintReference + "`.",
                ExitCodes.Usage);
        }

        LinkGuards.EnsureWritable(link);
        AppResolver apps = new(api);
        then = await CompleteStoreUrlAsync(context, apps, then, app, when.Platform, cancellationToken);

        (int Index, string Id, List<RoutingRule> Rules) first = Insert(link.RoutingRules, id, when, then, place, hintReference);
        IReadOnlyList<RuleProblem> problems = RulesValidator.Validate(first.Rules, index => index == first.Index, null);
        List<RuleProblem> blocking = RuleCommands.Blocking(problems);
        if (blocking.Count > 0)
        {
            string? hint = MissingStoreUrl(blocking, first.Index, then)
                ? await StoreUrlHintAsync(context, apps, cancellationToken)
                : null;
            throw RuleCommands.Invalid("The rule is not valid:", blocking, first.Rules, hint, null);
        }

        RuleCommands.PrintAdvice(context, problems, first.Rules);

        (int Index, string Id, List<RoutingRule> Rules) applied = first;
        LinkUpdate update = await RuleCommands.PatchAsync(
            context,
            api,
            link,
            current =>
            {
                // Built again from the rules read anew after a write conflict: a generated id is made
                // again, and a given id may be taken by now.
                applied = Insert(current.RoutingRules, id, when, then, place, hintReference);
                List<RuleProblem> refused = RuleCommands.Blocking(
                    RulesValidator.Validate(applied.Rules, index => index == applied.Index, null));
                if (refused.Count > 0)
                {
                    throw RuleCommands.Invalid("The rule is not valid:", refused, applied.Rules, null, null);
                }

                return new UpdateLinkRequest
                {
                    RoutingRules = Change.To<IReadOnlyList<RoutingRule>?>(applied.Rules),
                    ChangeNote = note ?? "Rule \"" + applied.Id + "\" added through the CLI.",
                };
            },
            hintReference,
            cancellationToken);

        LinkResponse saved = update.After;
        int savedIndex = RuleCommands.IndexOf(saved.RoutingRules, applied.Id);
        int number = (savedIndex >= 0 ? savedIndex : applied.Index) + 1;
        context.Output.Success(
            "Rule \"" + applied.Id + "\" added as rule " + RuleCommands.Number(number) + " of "
                + RuleCommands.Number(saved.RoutingRules.Count) + ", now version " + RuleCommands.Number(saved.Version) + ".");
        context.Output.WriteSectionLines("Routing", RuleDescriber.Describe(saved.RoutingRules));
        RoutingRule added = savedIndex >= 0 ? saved.RoutingRules[savedIndex] : applied.Rules[applied.Index];
        context.Output.Info("Check it: `" + RuleTestHint.For(added, hintReference) + "`");
        RuleCommands.WriteLink(context, saved);
        return ExitCodes.Success;
    }

    /// <summary>
    /// Inserts the new rule into a rule set: its id given (and free) or generated, its position from
    /// <c>--position</c>, <c>--before</c> or <c>--after</c>, by default right before the default rule.
    /// </summary>
    /// <param name="rules">The link's rules.</param>
    /// <param name="id">The id the rule should have, or <see langword="null"/> to generate one.</param>
    /// <param name="when">The rule's condition.</param>
    /// <param name="then">The rule's action, with its store URL completed.</param>
    /// <param name="place">The values of <c>--position</c>, <c>--before</c> and <c>--after</c>; at most one is set.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <returns>The 0-based index of the new rule, its id and the rules with it inserted.</returns>
    /// <exception cref="CliException">
    /// The id is taken or the position is after the default rule (exit code <see cref="ExitCodes.Usage"/>),
    /// or <c>--before</c>/<c>--after</c> names no rule (exit code <see cref="ExitCodes.NotFound"/>).
    /// </exception>
    internal static (int Index, string Id, List<RoutingRule> Rules) Insert(
        IReadOnlyList<RoutingRule> rules,
        string? id,
        RuleCondition when,
        RuleAction then,
        (int? Position, string? Before, string? After) place,
        string reference)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(then);
        ArgumentNullException.ThrowIfNull(reference);

        if (id is not null && RuleCommands.IndexOf(rules, id) >= 0)
        {
            throw new CliException(
                "The link already has a rule with the id " + id + ".",
                ExitCodes.Usage,
                RuleCommands.ShowHint(reference));
        }

        string ruleId = id ?? RuleConditionParsers.GenerateId(when, rules);
        int defaultIndex = RuleCommands.DefaultRuleIndex(rules);
        int max = (defaultIndex >= 0 ? defaultIndex : rules.Count) + 1;
        int index;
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

            index = position - 1;
        }
        else if (place.Before is string before)
        {
            index = RuleCommands.IndexOf(rules, before);
            if (index < 0)
            {
                throw RuleCommands.NoRuleWithId(before, reference);
            }
        }
        else if (place.After is string after)
        {
            int target = RuleCommands.IndexOf(rules, after);
            if (target < 0)
            {
                throw RuleCommands.NoRuleWithId(after, reference);
            }

            if (target + 2 > max)
            {
                throw RuleCommands.AfterDefault(target + 2, max);
            }

            index = target + 1;
        }
        else
        {
            index = max - 1;
        }

        List<RoutingRule> result = [.. rules];
        result.Insert(index, new RoutingRule { Id = ruleId, When = when, Then = then });
        return (index, ruleId, result);
    }

    /// <summary>
    /// Completes the store URL of the new rule: from the app <c>--app</c> names, or, for an
    /// <c>app-or-store</c> or <c>store-only</c> rule of exactly one platform without a store URL, from the
    /// only registered app of that platform.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="apps">Finds the registered apps.</param>
    /// <param name="then">The action as the options give it.</param>
    /// <param name="app">The value of <c>--app</c>, or <see langword="null"/>.</param>
    /// <param name="platforms">The rule's platforms, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The action with its store URL.</returns>
    /// <exception cref="CliException">
    /// <c>--app</c> names no app, or an app of both platforms when the rule names neither or both, or the
    /// app has no store page, or the key lacks <c>apps:read</c> for <c>--app</c>.
    /// </exception>
    private static async Task<RuleAction> CompleteStoreUrlAsync(
        CliContext context,
        AppResolver apps,
        RuleAction then,
        string? app,
        string[]? platforms,
        CancellationToken cancellationToken)
    {
        if (app is not null)
        {
            AppResponse chosen = await ChooseAppAsync(apps, app, platforms, cancellationToken);
            return then with { StoreUrl = AppRules.StoreUrl(chosen) };
        }

        if (then.StoreUrl is not null
            || then.Action is not (RoutingActionKind.AppOrStore or RoutingActionKind.StoreOnly)
            || platforms is not [string platform]
            || platform is not ("ios" or "android"))
        {
            return then;
        }

        IReadOnlyList<AppResponse>? registered = await TryListAppsAsync(context, apps, cancellationToken);
        AppResponse[] matching = registered is null
            ? []
            : [.. registered.Where(candidate => string.Equals(candidate.Platform?.Trim(), platform, StringComparison.OrdinalIgnoreCase))];
        if (matching.Length != 1)
        {
            return then;
        }

        AppResponse only = matching[0];
        string storeUrl = AppRules.StoreUrl(only);
        context.Output.Info("The store URL comes from the app " + only.BundleId + " (" + platform + ").");
        return then with { StoreUrl = storeUrl };
    }

    /// <summary>The one app an <c>--app</c> value names for this rule.</summary>
    /// <param name="apps">Finds the registered apps.</param>
    /// <param name="reference">The value of <c>--app</c>.</param>
    /// <param name="platforms">The rule's platforms, which pick the app when a bundle id is registered on both platforms.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The app.</returns>
    /// <exception cref="CliException">No app, or an app on both platforms that the rule's platforms do not decide.</exception>
    private static async Task<AppResponse> ChooseAppAsync(
        AppResolver apps,
        string reference,
        string[]? platforms,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AppResponse> found = await apps.ResolveAsync(reference, cancellationToken);
        if (found.Count == 1)
        {
            return found[0];
        }

        AppResponse[] forRule = [.. found.Where(candidate => platforms is not null
            && platforms.Contains(candidate.Platform?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase))];
        if (forRule.Length == 1)
        {
            return forRule[0];
        }

        string bundleId = found[0].BundleId;
        throw new CliException(
            "The bundle id " + bundleId + " is registered for iOS and for Android, so --app does not say which store page to use.",
            ExitCodes.Usage,
            "Name one with --app ios:" + bundleId + " or --app android:" + bundleId + ".");
    }

    /// <summary>The registered apps, or <see langword="null"/> when the key may not list them.</summary>
    /// <param name="context">The context of the invocation, for the <c>--verbose</c> line.</param>
    /// <param name="apps">Finds the registered apps.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The apps, or <see langword="null"/> on 403.</returns>
    private static async Task<IReadOnlyList<AppResponse>?> TryListAppsAsync(
        CliContext context,
        AppResolver apps,
        CancellationToken cancellationToken)
    {
        try
        {
            return await apps.ListAsync(cancellationToken);
        }
        catch (CliException ex) when (ex.InnerException is KyberwareApiException { StatusCode: 403 })
        {
            if (context.Verbose)
            {
                context.WriteVerbose("The registered apps were not read: this API key lacks the apps:read scope.");
            }

            return null;
        }
    }

    /// <summary>The hint for a rule without its store URL, with the registered apps when the key may list them.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="apps">Finds the registered apps.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns><c>Add --store-url &lt;url&gt; or --app &lt;bundle id&gt;.</c> and <c>Registered apps: …</c>.</returns>
    private static async Task<string> StoreUrlHintAsync(CliContext context, AppResolver apps, CancellationToken cancellationToken)
    {
        const string Hint = "Add --store-url <url> or --app <bundle id>.";
        IReadOnlyList<AppResponse>? registered = await TryListAppsAsync(context, apps, cancellationToken);
        if (registered is null || registered.Count == 0)
        {
            return Hint;
        }

        string[] bundleIds = [.. registered.Select(candidate => candidate.BundleId).Distinct(StringComparer.OrdinalIgnoreCase)];
        return Hint + " Registered apps: " + string.Join(", ", bundleIds) + ".";
    }

    /// <summary>Whether the problems include the missing store URL of the new rule.</summary>
    /// <param name="problems">The blocking problems.</param>
    /// <param name="index">The 0-based index of the new rule.</param>
    /// <param name="then">The new rule's action.</param>
    /// <returns><see langword="true"/> when the rule has no store URL and the server's validation asks for one.</returns>
    private static bool MissingStoreUrl(List<RuleProblem> problems, int index, RuleAction then)
    {
        string path = "rules[" + RuleCommands.Number(index) + "].then.store_url";
        return string.IsNullOrWhiteSpace(then.StoreUrl)
            && problems.Exists(problem => string.Equals(problem.Path, path, StringComparison.Ordinal));
    }

    /// <summary>Whether a condition holds at least one constraint.</summary>
    /// <param name="when">The condition built from the options.</param>
    /// <returns><see langword="true"/> when any condition option was given.</returns>
    private static bool HasCondition(RuleCondition when) =>
        when.Platform is not null
        || when.OsVersion is not null
        || when.AppVersion is not null
        || when.Country is not null
        || when.Region is not null
        || when.Language is not null
        || when.Channel is not null
        || when.TimeWindow is not null
        || when.Ab is not null;

    /// <summary>Refuses more than one of <c>--position</c>, <c>--before</c> and <c>--after</c>.</summary>
    /// <param name="position">The value of <c>--position</c>.</param>
    /// <param name="before">The value of <c>--before</c>.</param>
    /// <param name="after">The value of <c>--after</c>.</param>
    /// <exception cref="CliException">Two of them are given (exit code <see cref="ExitCodes.Usage"/>).</exception>
    internal static void CheckExclusive(int? position, string? before, string? after)
    {
        if (position is not null && before is not null)
        {
            throw RuleCommands.Exclusive("position", "before");
        }

        if (position is not null && after is not null)
        {
            throw RuleCommands.Exclusive("position", "after");
        }

        if (before is not null && after is not null)
        {
            throw RuleCommands.Exclusive("before", "after");
        }
    }

    /// <summary>Reads the time window options.</summary>
    /// <param name="start">The value of <c>--from</c>.</param>
    /// <param name="end">The value of <c>--to</c>.</param>
    /// <param name="hours">The values of <c>--hours</c>.</param>
    /// <param name="days">The values of <c>--days</c>.</param>
    /// <returns>The time window, or <see langword="null"/> when none of the options was given.</returns>
    /// <exception cref="CliException">A value cannot be read (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static TimeWindowPredicate? ReadTimeWindow(string? start, string? end, string[] hours, string[] days)
    {
        if (start is null && end is null && !Given(hours) && !Given(days))
        {
            return null;
        }

        return new TimeWindowPredicate
        {
            From = start is null ? null : Instant("--from", start),
            To = end is null ? null : Instant("--to", end),
            HoursUtc = Given(hours) ? RuleConditionParsers.ParseHours(hours) : null,
            DaysOfWeekUtc = Given(days) ? RuleConditionParsers.ParseDays(days) : null,
        };
    }

    /// <summary>Reads <c>--from</c> or <c>--to</c> by the rule of the rules document: an offset is required.</summary>
    /// <param name="option">The option name.</param>
    /// <param name="text">The value.</param>
    /// <returns>The instant.</returns>
    /// <exception cref="CliException">The value has no offset or is not a time (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static DateTimeOffset Instant(string option, string text) =>
        RuleTime.TryParse(text, out DateTimeOffset value) ? value : throw new CliException(option + TimeMessage, ExitCodes.Usage);

    /// <summary>Reads a list option through a parser when it was given.</summary>
    /// <param name="values">The option's values.</param>
    /// <param name="parse">The parser.</param>
    /// <returns>The parsed values, or <see langword="null"/> when the option was not given.</returns>
    private static string[]? ParseList(string[] values, Func<IEnumerable<string>, string[]> parse) =>
        Given(values) ? parse(values) : null;

    /// <summary>The values of a repeatable option; empty when it was not given.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="option">The option.</param>
    /// <returns>The values.</returns>
    private static string[] Values(ParseResult parse, Option<string[]> option) => parse.GetValue(option) ?? [];

    /// <summary>Whether a repeatable option was given.</summary>
    /// <param name="values">The option's values.</param>
    /// <returns><see langword="true"/> when it holds a value.</returns>
    private static bool Given(string[] values) => values.Length > 0;

    /// <summary>A text value, trimmed, or <see langword="null"/> when it is absent or blank.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value or <see langword="null"/>.</returns>
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A text option without a default.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> TextOption(string name, string helpName, string description) =>
        new(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>A repeatable list option: one value per token, each value may hold a comma list.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <param name="aliases">Other names of the option.</param>
    /// <returns>The option.</returns>
    private static Option<string[]> ListOption(string name, string helpName, string description, params string[] aliases) =>
        new(name, aliases)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
}
