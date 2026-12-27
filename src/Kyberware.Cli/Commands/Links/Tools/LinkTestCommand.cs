using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// <c>kyberware links test [&lt;link&gt;]</c>: asks the server's simulator where a link sends a client
/// described by a preset and options, and shows the decision and the trace rule by rule. Nothing is
/// written and no click is counted; <c>POST …/simulate</c> is a read and carries no idempotency key.
/// </summary>
internal sealed class LinkTestCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Show where a link sends a given client, rule by rule, without counting a click.";

    /// <summary>The information line when neither a preset nor a client option was given.</summary>
    internal const string NoClientMessage = "No client was described, so the server treats it as unknown in every respect.";

    /// <summary>The warning for a crawler, which the edge always answers with the preview page.</summary>
    internal const string CrawlerWarning =
        "On the edge a crawler gets the Open Graph preview page (200); the result shows what the rules chose.";

    /// <summary>The sentence added to the serve warning of a link that is not live.</summary>
    internal const string NotLiveSuffix = " The simulation evaluates the rules as if the link were live.";

    /// <summary>The columns of <c>--list-presets</c>.</summary>
    private static readonly Column<SimulationPreset>[] PresetColumns =
    [
        new("Preset", preset => preset.Name),
        new("Platform", preset => preset.Platform),
        new("Channel", preset => preset.Channel),
        new("OS version", preset => preset.OsVersion),
    ];

    /// <summary>The columns of the <c>Trace</c> section of a table.</summary>
    private static readonly Column<SimulationStep>[] TraceColumns =
    [
        new("#", step => step.RuleNumber.ToString(CultureInfo.InvariantCulture), AlignRight: true),
        new("Rule", step => step.RuleId),
        new("Result", TraceText.Result),
        new("Reason", TraceText.Reason),
    ];

    /// <summary>The columns of the CSV format: one record per rule, with the values of the API.</summary>
    private static readonly Column<SimulationStep>[] CsvColumns =
    [
        new("rule_number", step => step.RuleNumber.ToString(CultureInfo.InvariantCulture)),
        new("rule_id", step => step.RuleId),
        new("result", step => step.Result),
        new("reason", step => step.Reason),
        new("detail", step => step.Detail),
    ];

    /// <summary>The <c>&lt;link&gt;</c> argument, optional because of <c>--list-presets</c>.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument(optional: true);

    /// <summary><c>--domain</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary><c>--preset</c>.</summary>
    private readonly Option<string?> _preset = Text(
        "--preset",
        "name",
        "A described client, for example iphone-instagram; --list-presets lists them. Options given as well override its values.");

    /// <summary><c>--platform</c>.</summary>
    private readonly Option<string?> _platform = Text(
        "--platform",
        "ios|android|desktop|other|unknown",
        "The platform of the client: " + ClientVocabulary.PlatformList + ".");

    /// <summary><c>--os-version</c>, alias <c>--os</c>.</summary>
    private readonly Option<string?> _osVersion = Text(
        "--os-version",
        "version",
        "The operating system version of the client, for example 17.4.",
        "--os");

    /// <summary><c>--app-version</c>.</summary>
    private readonly Option<string?> _appVersion = Text(
        "--app-version",
        "version",
        "The version of the app the client opens the link in, for example 2.1.");

    /// <summary><c>--country</c>.</summary>
    private readonly Option<string?> _country = Text("--country", "CC", "The two-letter country code of the client, for example SK.");

    /// <summary><c>--region</c>.</summary>
    private readonly Option<string?> _region = Text(
        "--region",
        "code",
        "The ISO 3166-2 region code of the client without the country, for example BL.");

    /// <summary><c>--language</c>, alias <c>--lang</c>.</summary>
    private readonly Option<string?> _language = Text(
        "--language",
        "tag",
        "The language of the client, for example sk or en-US.",
        "--lang");

    /// <summary><c>--channel</c>.</summary>
    private readonly Option<string?> _channel = Text(
        "--channel",
        "name",
        "How the client arrived, one of: " + ClientVocabulary.ChannelList + ".");

    /// <summary><c>--at</c>.</summary>
    private readonly Option<string?> _at = Text(
        "--at",
        "time",
        "The instant the time windows are checked at, in ISO 8601, for example 2026-12-24T18:00 (local time). Default: now.");

    /// <summary><c>--ua</c>.</summary>
    private readonly Option<string?> _userAgent = Text(
        "--ua",
        "text",
        "A user agent. The server reads only the platform from it; options given as well win.");

    /// <summary><c>--click-id</c>.</summary>
    private readonly Option<string?> _clickId = Text(
        "--click-id",
        "text",
        "The click id the A/B bucket is computed from. Default: simulation.");

    /// <summary><c>--list-presets</c>.</summary>
    private readonly Option<bool> _listPresets = new("--list-presets")
    {
        Description = "List the described clients --preset accepts. Needs no sign-in.",
    };

    /// <summary>Builds the command; the instance holds its options.</summary>
    private LinkTestCommand()
    {
    }

    /// <summary>Builds <c>kyberware links test</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new LinkTestCommand().Build(services);
    }

    /// <summary>Adds the arguments, options and action to a new command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    private Command Build(CliServices services)
    {
        Command command = new("test", Description);
        command.Arguments.Add(_link);
        command.Options.Add(_domain);
        command.Options.Add(_preset);
        command.Options.Add(_platform);
        command.Options.Add(_osVersion);
        command.Options.Add(_appVersion);
        command.Options.Add(_country);
        command.Options.Add(_region);
        command.Options.Add(_language);
        command.Options.Add(_channel);
        command.Options.Add(_at);
        command.Options.Add(_userAgent);
        command.Options.Add(_clickId);
        command.Options.Add(_listPresets);

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, ParseResult parse, CancellationToken cancellationToken)
    {
        if (parse.GetValue(_listPresets))
        {
            // Local: answers before any profile is resolved, so it needs no sign-in.
            context.Output.WriteList(SimulationPresets.All, PresetColumns);
            return ExitCodes.Success;
        }

        string? reference = parse.GetValue(_link);
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new CliException(
                "Name the link to test.",
                ExitCodes.Usage,
                "For example `kyberware links test autumn --preset iphone-safari`; --list-presets lists the presets.");
        }

        SimulationPreset? preset = FindPreset(parse.GetValue(_preset));
        (SimulateRequest request, bool clientDescribed) = BuildRequest(context, parse, preset);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver domains = new(api);
        ResolvedLink resolved = await new LinkResolver(api, domains).ResolveAsync(reference, parse.GetValue(_domain), cancellationToken);
        LinkResponse link = resolved.Link;

        SimulateResponse result = await api.SendAsync<SimulateRequest, SimulateResponse>(
            HttpMethod.Post,
            LinkApi.Simulate(link.Id),
            request,
            idempotencyKey: null,
            cancellationToken);

        // Read before anything is written, so a failing domain list leaves no half output behind.
        DomainResponse? domain = await domains.TryGetAsync(link.DomainId, cancellationToken);

        IReadOnlyList<SimulationStep> trace = result.Trace ?? [];
        int? matchedPosition = PositionOf(link.RoutingRules, result.MatchedRuleId);
        RuleAction? action = matchedPosition is int position ? link.RoutingRules[position - 1]?.Then : null;

        LinkTestResult document = new()
        {
            LinkId = link.Id,
            ShortUrl = link.ShortUrl,
            LinkStatus = LinkStatus.Of(link, context.Now),
            Preset = preset?.Name,
            Request = request,
            Result = result,
        };

        switch (context.Output.Format)
        {
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                context.Output.WriteObject(document);
                break;
            case OutputFormat.Csv:
                context.Output.WriteList(trace, CsvColumns);
                break;
            default:
                WriteTable(context, document, link, trace, matchedPosition, action);
                break;
        }

        Warn(context, domain, link, request, trace, matchedPosition);
        InformAboutMissingFacts(context, link, request, trace, matchedPosition);

        if (!clientDescribed)
        {
            context.Output.Info(NoClientMessage);
        }

        if (preset is null && !context.IsMachineFormat)
        {
            context.Output.Info(
                "Presets: " + SimulationPresets.Names
                    + ". Describe your own client with --platform, --os-version, --country, --language, --channel, --app-version, --at and --ua.");
        }

        return ExitCodes.Success;
    }

    /// <summary>Writes the table format: the result, the trace and the details of the decision.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="document">The result document.</param>
    /// <param name="link">The link.</param>
    /// <param name="trace">The trace.</param>
    /// <param name="matchedPosition">The 1-based position of the matched rule in the link's rules, or <see langword="null"/>.</param>
    /// <param name="action">The action of the matched rule, or <see langword="null"/>.</param>
    private static void WriteTable(
        CliContext context,
        LinkTestResult document,
        LinkResponse link,
        IReadOnlyList<SimulationStep> trace,
        int? matchedPosition,
        RuleAction? action)
    {
        SimulateResponse result = document.Result;
        context.Output.WriteDetails(
            document,
            [
                ("Link", LinkDisplay.ShortLink(link)),
                ("Client", ClientDescription.Describe(document.Request, context.LocalTimeZone)),
                ("Result", DecisionText.Describe(result, action)),
                ("Rule", DescribeMatchedRule(result.MatchedRuleId, matchedPosition)),
            ]);

        if (trace.Count == 0)
        {
            context.Output.WriteSectionLines("Trace", [TraceText.NoRules]);
        }
        else
        {
            context.Output.WriteSectionList("Trace", trace, TraceColumns);
        }

        List<(string Label, string? Value)> details = [];
        if (DecisionText.ShowsWebUrl(result, action))
        {
            details.Add(("Web URL", result.Url));
        }

        if (!string.IsNullOrWhiteSpace(result.StoreUrl))
        {
            details.Add(("Store URL", result.StoreUrl));
        }

        details.Add(("Deep link path", string.IsNullOrWhiteSpace(result.DeeplinkPath) ? null : result.DeeplinkPath));
        details.Add(("A/B bucket", result.AbBucket?.ToString(CultureInfo.InvariantCulture)));
        details.Add(("A/B variant", string.IsNullOrWhiteSpace(result.AbVariant) ? null : result.AbVariant));
        details.Add(("Consent mode", DescribeConsentMode(result.ConsentMode)));
        context.Output.WriteSection(null, details);
    }

    /// <summary>Warns about what the simulation cannot show: the serve state, the domain, crawlers and a contradicting trace.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="domain">The link's domain, or <see langword="null"/> when it is unknown or the key may not list domains.</param>
    /// <param name="link">The link.</param>
    /// <param name="request">The simulated client.</param>
    /// <param name="trace">The trace.</param>
    /// <param name="matchedPosition">The 1-based position of the matched rule, or <see langword="null"/>.</param>
    private static void Warn(
        CliContext context,
        DomainResponse? domain,
        LinkResponse link,
        SimulateRequest request,
        IReadOnlyList<SimulationStep> trace,
        int? matchedPosition)
    {
        if (LinkStatus.ServeWarning(link, context.Now, context.LocalTimeZone) is { } serve)
        {
            context.Output.Warning(serve + NotLiveSuffix);
        }

        if (LinkStatus.DomainWarning(domain) is { } switchedOff)
        {
            context.Output.Warning(switchedOff);
        }

        if (string.Equals(request.Channel, ChannelNames.Crawler, StringComparison.Ordinal))
        {
            context.Output.Warning(CrawlerWarning);
        }

        SimulationStep? firstMatch =
            trace.FirstOrDefault(step => string.Equals(step.Result, SimulationResults.Matched, StringComparison.Ordinal));
        if (firstMatch?.RuleNumber is int traced && matchedPosition is int decided && traced != decided)
        {
            context.Output.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"The server's trace disagrees with its decision; the decision (rule {decided}) is what the edge does."));
        }
    }

    /// <summary>
    /// Points out the rules before the matched one that lost only because the client has no country,
    /// language or region, which no preset sets, with the option that would test them.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="link">The link.</param>
    /// <param name="request">The simulated client.</param>
    /// <param name="trace">The trace.</param>
    /// <param name="matchedPosition">The 1-based position of the matched rule, or <see langword="null"/> when none matched.</param>
    private static void InformAboutMissingFacts(
        CliContext context,
        LinkResponse link,
        SimulateRequest request,
        IReadOnlyList<SimulationStep> trace,
        int? matchedPosition)
    {
        foreach (SimulationStep step in trace)
        {
            int number = step.RuleNumber;
            if (!string.Equals(step.Result, SimulationResults.NotMatched, StringComparison.Ordinal)
                || number < 1
                || number > link.RoutingRules.Count
                || (matchedPosition is int matched && number >= matched))
            {
                continue;
            }

            RoutingRule? rule = link.RoutingRules[number - 1];
            if (rule is null || rule.When is not { } when)
            {
                continue;
            }

            InformIfMissing(context, number, rule.Id, "country", request.Country, when.Country);
            InformIfMissing(context, number, rule.Id, "language", request.Language, when.Language);
            InformIfMissing(context, number, rule.Id, "region", request.Region, when.Region);
        }
    }

    /// <summary>Writes the information line for one fact a rule needs and the client lacks.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="number">The 1-based rule number.</param>
    /// <param name="id">The rule id.</param>
    /// <param name="fact">The fact: <c>country</c>, <c>language</c> or <c>region</c>, also the option name.</param>
    /// <param name="given">The value the client has, or <see langword="null"/>.</param>
    /// <param name="required">The values the rule accepts, or <see langword="null"/>.</param>
    private static void InformIfMissing(CliContext context, int number, string id, string fact, string? given, string[]? required)
    {
        if (!string.IsNullOrWhiteSpace(given))
        {
            return;
        }

        string? first = required?.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        if (first is null)
        {
            return;
        }

        string value = first.Contains(' ', StringComparison.Ordinal) ? "\"" + first + "\"" : first;
        context.Output.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Rule {number} \"{id}\" needs a {fact} and the client has none; add --{fact} {value} to test it."));
    }

    /// <summary>Finds a preset, or fails with the list of presets.</summary>
    /// <param name="name">The value of <c>--preset</c>, or <see langword="null"/>.</param>
    /// <returns>The preset, or <see langword="null"/> when none was given.</returns>
    /// <exception cref="CliException">There is no preset of that name (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static SimulationPreset? FindPreset(string? name)
    {
        if (name is null)
        {
            return null;
        }

        return SimulationPresets.Find(name)
            ?? throw new CliException(
                "There is no preset named " + name.Trim() + ". Presets: " + SimulationPresets.Names + ".",
                ExitCodes.Usage);
    }

    /// <summary>
    /// Builds the request: the preset's values, then the options given, each checked first, so that the message about a
    /// wrong value names the option. The server also reads a version without a number as an unknown version.
    /// </summary>
    /// <param name="context">The context of the invocation, for the time zone of <c>--at</c>.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="preset">The preset, or <see langword="null"/>.</param>
    /// <returns>The request, and whether a preset or any client option described the client.</returns>
    /// <exception cref="CliException">A value cannot be used (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private (SimulateRequest Request, bool ClientDescribed) BuildRequest(CliContext context, ParseResult parse, SimulationPreset? preset)
    {
        string? platformText = parse.GetValue(_platform);
        string? osText = parse.GetValue(_osVersion);
        string? appText = parse.GetValue(_appVersion);
        string? countryText = parse.GetValue(_country);
        string? channelText = parse.GetValue(_channel);
        string? regionText = parse.GetValue(_region);
        string? language = NullIfBlank(parse.GetValue(_language));
        string? userAgent = NullIfBlank(parse.GetValue(_userAgent));
        string? atText = parse.GetValue(_at);

        string? platform = platformText is null ? preset?.Platform : ParsePlatform(platformText);
        string? osVersion = osText is null ? preset?.OsVersion : ParseVersion("--os-version", osText);
        string? appVersion = appText is null ? null : ParseVersion("--app-version", appText);
        string? country = countryText is null ? null : ParseCountry(countryText);
        string? region = regionText is null ? null : ParseRegion(regionText);
        string? channel = channelText is null ? preset?.Channel : ParseChannel(channelText);
        DateTimeOffset? at = atText is null ? null : TimeArgument.Parse(atText, context.LocalTimeZone);

        SimulateRequest request = new()
        {
            UserAgent = userAgent ?? preset?.UserAgent,
            Platform = platform,
            Country = country,
            Region = region,
            Language = language,
            OsVersion = osVersion,
            AppVersion = appVersion,
            Channel = channel,
            At = at,
            ClickId = NullIfBlank(parse.GetValue(_clickId)),
        };

        bool described = preset is not null
            || platformText is not null
            || osText is not null
            || appText is not null
            || countryText is not null
            || channelText is not null
            || regionText is not null
            || language is not null
            || userAgent is not null;
        return (request, described);
    }

    /// <summary>Reads <c>--platform</c>.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The platform name in lower case.</returns>
    /// <exception cref="CliException">The value is not a platform the server knows.</exception>
    private static string ParsePlatform(string value) =>
        ClientVocabulary.PlatformName(value)
            ?? throw new CliException("--platform must be " + ClientVocabulary.PlatformList + ".", ExitCodes.Usage);

    /// <summary>Reads <c>--channel</c>.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The channel name.</returns>
    /// <exception cref="CliException">The value is not a channel the server knows.</exception>
    private static string ParseChannel(string value) =>
        ClientVocabulary.ChannelName(value)
            ?? throw new CliException("--channel must be one of: " + ClientVocabulary.ChannelList + ".", ExitCodes.Usage);

    /// <summary>Reads <c>--country</c>: two letters, written in upper case.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The country code in upper case.</returns>
    /// <exception cref="CliException">
    /// The value is not two letters; a known three-letter code adds the two-letter one to use.
    /// </exception>
    private static string ParseCountry(string value)
    {
        string code = value.Trim();
        if (code.Length == 2 && char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1]))
        {
            return code.ToUpperInvariant();
        }

        const string Message = "--country must be a two-letter country code such as SK.";
        string? alpha2 = CountryCodes.FromAlpha3(code);
        throw new CliException(alpha2 is null ? Message : Message + " Use " + alpha2 + ".", ExitCodes.Usage);
    }

    /// <summary>Reads <c>--region</c>: an ISO 3166-2 subdivision code without the country, written in upper case.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The region code in upper case.</returns>
    /// <exception cref="CliException">
    /// The value is not 1 to 3 ASCII letters or digits; a full <c>CC-SUB</c> code adds the subdivision code to use.
    /// </exception>
    private static string ParseRegion(string value)
    {
        string code = value.Trim();
        if (RuleConditionParsers.IsRegionCode(code))
        {
            return code.ToUpperInvariant();
        }

        const string Message = "--region must be an ISO 3166-2 region code without the country, such as BL.";
        string? sub = RuleConditionParsers.SubdivisionFromIso31662(code);
        throw new CliException(sub is null ? Message : Message + " Use " + sub + ".", ExitCodes.Usage);
    }

    /// <summary>Reads a version option, which the server would silently treat as unknown when it holds no number.</summary>
    /// <param name="option">The option name, for the message.</param>
    /// <param name="value">The value as typed.</param>
    /// <returns>The value, trimmed.</returns>
    /// <exception cref="CliException">The value is not a version such as 17 or 17.4.1.</exception>
    private static string ParseVersion(string option, string value)
    {
        string version = value.Trim();
        return VersionComparer.TryNormalize(version, out _)
            ? version
            : throw new CliException(option + " must be a version such as 17 or 17.4.1.", ExitCodes.Usage);
    }

    /// <summary>The 1-based position of a rule id in the link's rules.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="ruleId">The id, or <see langword="null"/> for none.</param>
    /// <returns>The position, or <see langword="null"/> when there is no id or it is not among the rules.</returns>
    private static int? PositionOf(IReadOnlyList<RoutingRule> rules, string? ruleId)
    {
        if (string.IsNullOrEmpty(ruleId))
        {
            return null;
        }

        for (int i = 0; i < rules.Count; i++)
        {
            if (string.Equals(rules[i]?.Id, ruleId, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return null;
    }

    /// <summary>The <c>Rule</c> row: <c>&lt;n&gt; "&lt;id&gt;"</c>, or <c>none</c>.</summary>
    /// <param name="ruleId">The matched rule id, or <see langword="null"/>.</param>
    /// <param name="position">Its position in the link's rules, or <see langword="null"/>.</param>
    /// <returns>The value of the row.</returns>
    private static string DescribeMatchedRule(string? ruleId, int? position)
    {
        if (string.IsNullOrEmpty(ruleId))
        {
            return "none";
        }

        string quoted = "\"" + ruleId + "\"";
        return position is int number ? number.ToString(CultureInfo.InvariantCulture) + " " + quoted : quoted;
    }

    /// <summary>The words for a consent mode: <c>off</c>, <c>aggregate only</c> or <c>full</c>.</summary>
    /// <param name="mode">The mode as the server names it.</param>
    /// <returns>The words, or the name itself for a mode this CLI does not know.</returns>
    private static string DescribeConsentMode(string mode) => mode switch
    {
        "aggregate_only" => "aggregate only",
        _ => mode,
    };

    /// <summary>Turns a blank value into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A text option without a default.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <param name="aliases">Further names of the option.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Text(string name, string helpName, string description, params string[] aliases) =>
        new(name, aliases)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.ExactlyOne,
        };
}
