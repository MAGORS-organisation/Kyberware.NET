using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Infrastructure;

namespace Kyberware.Control.Features.Links;

/// <summary>
/// Answers "what happens for an iPhone 15 on iOS 18 in Slovakia, opened from Instagram" without
/// generating a click.
/// </summary>
/// <remarks>
/// <para>
/// The decision itself comes from <see cref="IRoutingEngine"/> — the very engine the edge runs — so
/// the simulator can never disagree with production about which rule wins. What this class adds is
/// the part the engine has no reason to produce on the hot path: a step per rule saying why it
/// matched or why it lost. Each condition is checked for that explanation with the engine's own check,
/// <see cref="RoutingEngine.FirstFailingField"/>, not with a second matcher: the trace compares values
/// exactly as the edge does (trimmed, blank values skipped, languages by primary subtag) and names the
/// field the engine stopped on, so it can never contradict <see cref="SimulateResponse.MatchedRuleId"/>.
/// </para>
/// <para>
/// Nothing is written. No click event, no rate-limited resolve, no attribution — which is what makes
/// the endpoint safe to call from a UI on every keystroke of a rule editor.
/// </para>
/// </remarks>
public static class SimulateLink
{
    /// <summary>Click identifier used when the caller supplies none, so a simulation is reproducible.</summary>
    private const string SampleClickId = "simulation";

    /// <summary>The most characters of a user agent. Browsers inside of an app have the longest ones, with some hundred.</summary>
    internal const int MaxUserAgentLength = 4_096;

    /// <summary>
    /// The most characters of a country, a region, a language, or a version, also in a sentence of the trace. The trace can repeat
    /// the value for each rule.
    /// </summary>
    internal const int MaxFactLength = 64;

    /// <summary>Runs the simulation.</summary>
    /// <param name="id">The link identifier, as text because identifiers are 64 bit.</param>
    /// <param name="request">The client to simulate.</param>
    /// <param name="links">Link storage.</param>
    /// <param name="engine">The routing engine the edge itself runs.</param>
    /// <param name="classifier">
    /// The edge client classifier, when this deployment co-hosts one. Absent in the ordinary
    /// two-process topology, in which case the explicit fields of the request are used and a
    /// deliberately simple user agent heuristic fills the gaps.
    /// </param>
    /// <param name="timeProvider">Clock, for the default evaluation instant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision and the per-rule trace, or 404 when there is no such link.</returns>
    public static async Task<IResult> HandleAsync(
        string id,
        SimulateRequest request,
        LinkRepository links,
        IRoutingEngine engine,
        IClientClassifier? classifier,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(timeProvider);

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(request.Platform) && !PlatformNames.TryParse(request.Platform, out _))
        {
            errors["platform"] = ["The platform must be one of: " + string.Join(", ", PlatformNames.All) + "."];
        }

        if (!string.IsNullOrWhiteSpace(request.Channel) && !ChannelNames.TryParse(request.Channel, out _))
        {
            errors["channel"] = ["The channel must be one of: " + string.Join(", ", ChannelNames.All) + "."];
        }

        TextLimit.Check(request.UserAgent, MaxUserAgentLength, "user_agent", errors);
        TextLimit.Check(request.Country, MaxFactLength, "country", errors);
        TextLimit.Check(request.Region, MaxFactLength, "region", errors);
        TextLimit.Check(request.Language, MaxFactLength, "language", errors);
        TextLimit.Check(request.OsVersion, MaxFactLength, "os_version", errors);
        TextLimit.Check(request.AppVersion, MaxFactLength, "app_version", errors);
        TextLimit.Check(request.ClickId, IssueClaimCode.MaxClickIdLength, "click_id", errors);

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors);
        }

        if (!LinkId.TryParse(id, out long linkId))
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        // The tenant query filter is what makes a foreign identifier indistinguishable from an
        // unknown one, so no ownership comparison appears here.
        Link? link = await links.GetAsync(linkId, includeQuarantined: true, cancellationToken);

        if (link is null)
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        LinkSnapshot? snapshot = await links.GetSnapshotAsync(link.Id, cancellationToken);

        if (snapshot is null || snapshot.Id != link.Id || snapshot.TenantId != link.TenantId)
        {
            return KyberwareProblem.NotFound("There is no link with that identifier.");
        }

        DateTimeOffset at = EvaluationInstant(request.At, timeProvider);
        ClientContext client = BuildClient(request, classifier, at);
        string clickId = string.IsNullOrWhiteSpace(request.ClickId) ? SampleClickId : request.ClickId.Trim();

        // The simulation assumes a visitor who accepted, so that the operator sees the fullest URL
        // the tenant's own configuration permits. The effective mode is reported back, which is what
        // tells them whether that assumption is reachable at all.
        ConsentDecision consent = ConsentGate.Evaluate(
            snapshot.TenantConsentMode,
            snapshot.DomainConsentMode,
            new ConsentSignal { Analytics = true, Attribution = true, Source = "simulation", Timestamp = at });

        IReadOnlyList<RoutingRule> rules = snapshot.RoutingRules;
        RoutingDecision decision = engine.Evaluate(rules, client, consent, clickId);

        string? webUrl = UsableUrl(RoutingUrlBuilder.BuildWebUrl(decision, snapshot, client, clickId, consent));

        string? storeUrl = decision.Kind is DecisionKind.Store or DecisionKind.Interstitial
            ? UsableUrl(RoutingUrlBuilder.BuildStoreUrl(decision, snapshot, client, clickId, consent))
            : null;

        // A link can have its target only in its rules. The edge node answers 404 when the rule that decides has nothing to
        // send the client to. A deep link is enough only when it is a web URL itself: the page with a button needs a fallback.
        bool hasDestination = decision.Kind switch
        {
            DecisionKind.Web => webUrl is not null,
            DecisionKind.Store or DecisionKind.Interstitial => storeUrl is not null,
            DecisionKind.AppDirect => webUrl is not null
                || RoutingUrlBuilder.BuildDeeplinkUrl(decision, snapshot, customScheme: null, clickId, consent) is not null,
            _ => false,
        };
        DecisionKind kind = hasDestination || decision.Kind == DecisionKind.Blocked ? decision.Kind : DecisionKind.NotFound;

        return TypedResults.Ok(new SimulateResponse
        {
            MatchedRuleId = decision.MatchedRuleId.Length == 0 ? null : decision.MatchedRuleId,
            Decision = DecisionNames.From(kind, client.Platform),
            Url = hasDestination ? webUrl : null,
            DeeplinkPath = hasDestination ? decision.DeeplinkPath ?? snapshot.DeeplinkPath : null,
            StoreUrl = hasDestination ? storeUrl : null,
            AbBucket = decision.AbBucket ?? ConsistentBucket.Of(clickId),
            AbVariant = decision.AbVariant,
            ConsentMode = ConsentModeName(consent.EffectiveMode),
            Trace = BuildTrace(rules, client, at, clickId, SimulationVocabulary.English),
        });
    }

    /// <summary>Takes a URL only when the edge node would redirect to it.</summary>
    /// <param name="url">The URL as built. Without a stored target, it is only a query string.</param>
    /// <returns>The URL, or <see langword="null"/> when it is no absolute web URL, or when it is too long.</returns>
    /// <remarks>
    /// The check of the edge node also refuses a user name and a control character. No stored URL has them, because
    /// <see cref="TargetUrlPolicy"/> refuses them on each write.
    /// </remarks>
    private static string? UsableUrl(string url) =>
        url.Length <= TargetUrlPolicy.MaxUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
        && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            ? url
            : null;

    /// <summary>Picks the instant the rules are evaluated at.</summary>
    /// <param name="requested">The instant the caller asked for, if any.</param>
    /// <param name="timeProvider">Clock, for the default.</param>
    /// <returns>The requested instant, or now when none was given.</returns>
    /// <remarks>
    /// The default <see cref="DateTimeOffset"/> counts as none. The engine reads a default
    /// <see cref="ClientContext.ReceivedAt"/> as "no timestamp" and evaluates time windows at its own
    /// clock, so explaining the rules at that value would let the trace disagree with the decision.
    /// </remarks>
    internal static DateTimeOffset EvaluationInstant(DateTimeOffset? requested, TimeProvider timeProvider) =>
        requested is { } instant && instant != default ? instant : timeProvider.GetUtcNow();

    /// <summary>Builds the client the rules are evaluated against.</summary>
    /// <param name="request">The simulation request.</param>
    /// <param name="classifier">The edge classifier when one is available.</param>
    /// <param name="at">The instant to evaluate at.</param>
    /// <returns>The classified client.</returns>
    /// <remarks>
    /// Explicit fields always win over anything derived from the user agent. A marketer testing "what
    /// happens in Germany" has said what they mean, and a user agent string pasted alongside must not
    /// silently override it.
    /// </remarks>
    internal static ClientContext BuildClient(
        SimulateRequest request,
        IClientClassifier? classifier,
        DateTimeOffset at)
    {
        ClientContext derived = ClassifyUserAgent(request.UserAgent, classifier, at);

        Platform platform = PlatformNames.TryParse(request.Platform, out Platform named) ? named : derived.Platform;
        ClientChannel channel = ChannelNames.TryParse(request.Channel, out ClientChannel given) ? given : derived.Channel;

        string? osVersion = Normalize(request.OsVersion) ?? derived.OsVersion;
        string? appVersion = Normalize(request.AppVersion);

        return new ClientContext
        {
            Platform = platform,
            DeviceClass = DeviceClassFor(platform),
            Channel = channel,
            UaFamily = derived.UaFamily,
            OsFamily = derived.OsFamily,
            OsVersion = osVersion,
            AppVersion = appVersion,
            Country = string.IsNullOrWhiteSpace(request.Country)
                ? null
                : request.Country.Trim().ToUpperInvariant(),
            Region = string.IsNullOrWhiteSpace(request.Region) ? null : request.Region.Trim(),
            Language = string.IsNullOrWhiteSpace(request.Language)
                ? null
                : request.Language.Trim().ToLowerInvariant(),
            IsCrawler = channel == ClientChannel.Crawler,
            ReceivedAt = at,
        };
    }

    /// <summary>
    /// Classifies a pasted user agent, using the edge classifier when the process has one.
    /// </summary>
    /// <param name="userAgent">The user agent string, or <see langword="null"/>.</param>
    /// <param name="classifier">The edge classifier, when registered.</param>
    /// <param name="at">The instant to stamp on the synthetic request.</param>
    /// <returns>The derived context, or an empty one.</returns>
    /// <remarks>
    /// The fallback heuristic is deliberately shallow. Real classification — the crawler catalogue,
    /// the in-app webview catalogue, reverse DNS bot verification — belongs to the edge and stays
    /// there; duplicating it here would create a second implementation that quietly drifts, and a
    /// simulator that disagrees with production is worse than no simulator. What is left is enough to
    /// turn a pasted user agent into a platform, and the operator can always state the platform
    /// outright.
    /// </remarks>
    private static ClientContext ClassifyUserAgent(
        string? userAgent,
        IClientClassifier? classifier,
        DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return ClientContext.Empty;
        }

        if (classifier is not null)
        {
            return classifier.Classify(new ClientRequest
            {
                Host = "simulation.invalid",
                Path = "/",
                UserAgent = userAgent,
                ReceivedAt = at,
            });
        }

        Platform platform = Platform.Unknown;
        string? osFamily = null;

        if (userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains(" iOS", StringComparison.OrdinalIgnoreCase))
        {
            platform = Platform.Ios;
            osFamily = "iOS";
        }
        else if (userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase))
        {
            platform = Platform.Android;
            osFamily = "Android";
        }
        else if (userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("X11", StringComparison.OrdinalIgnoreCase))
        {
            platform = Platform.Desktop;
            osFamily = "Desktop";
        }

        return new ClientContext
        {
            Platform = platform,
            DeviceClass = DeviceClassFor(platform),
            Channel = ClientChannel.Browser,
            OsFamily = osFamily,
            ReceivedAt = at,
        };
    }

    /// <summary>
    /// Explains every rule in evaluation order, so a marketer can see why rule 2 lost.
    /// </summary>
    /// <param name="rules">The rule set.</param>
    /// <param name="client">The simulated client.</param>
    /// <param name="at">The instant time windows are evaluated against.</param>
    /// <param name="clickId">The click identifier the A/B bucket is derived from.</param>
    /// <param name="words">The vocabulary the explanation is written with.</param>
    /// <returns>One step per rule.</returns>
    /// <remarks>
    /// The walk is the engine's: a rule without an action is skipped, a rule without a condition is the
    /// default rule and matches, and every other rule is checked with
    /// <see cref="RoutingEngine.FirstFailingField"/>. The first rule that matches is therefore the rule the
    /// engine returned.
    /// </remarks>
    internal static List<SimulationStep> BuildTrace(
        IReadOnlyList<RoutingRule> rules,
        ClientContext client,
        DateTimeOffset at,
        string clickId,
        SimulationVocabulary words)
    {
        short bucket = ConsistentBucket.Of(clickId);
        List<SimulationStep> trace = new(rules.Count);
        bool decided = false;

        foreach (RoutingRule? rule in rules)
        {
            (string result, string reason, string? detail) = decided
                ? (SimulationResults.NotEvaluated, SimulationReasons.EarlierRuleMatched, null)
                : Check(rule, client, at, bucket, words);

            trace.Add(new SimulationStep
            {
                RuleNumber = trace.Count + 1,
                RuleId = rule?.Id ?? string.Empty,
                Result = result,
                Reason = reason,
                Detail = detail,
            });
            decided |= result == SimulationResults.Matched;
        }

        return trace;
    }

    /// <summary>Checks one rule as the engine does.</summary>
    /// <param name="rule">The rule. Only a rule set that was written into the database can have an empty place.</param>
    /// <param name="client">The simulated client.</param>
    /// <param name="at">The instant time windows are evaluated against.</param>
    /// <param name="bucket">The A/B bucket derived from the click identifier.</param>
    /// <param name="words">The vocabulary the explanation is written with.</param>
    /// <returns>The result, the reason and the sentence of the step.</returns>
    private static (string Result, string Reason, string? Detail) Check(
        RoutingRule? rule,
        ClientContext client,
        DateTimeOffset at,
        short bucket,
        SimulationVocabulary words)
    {
        if (rule?.Then is null)
        {
            return (SimulationResults.NotMatched, SimulationReasons.NoAction, null);
        }

        if (rule.When is null)
        {
            return (SimulationResults.Matched, SimulationReasons.DefaultRule, null);
        }

        RuleConditionField failed = RoutingEngine.FirstFailingField(rule, client, at, bucket, out _);
        string[] unknown = rule.When.Unknown?.Keys.ToArray() ?? [];

        return failed switch
        {
            RuleConditionField.None => (
                SimulationResults.Matched,
                SimulationReasons.ConditionsMet,
                unknown.Length == 0 ? null : SimulationVocabulary.Format(words.BlocksWithoutUnknown, Join(unknown))),
            RuleConditionField.Unknown => (
                SimulationResults.NotMatched, unknown[0], SimulationVocabulary.Format(words.ReasonUnknown, Join(unknown))),
            _ => (SimulationResults.NotMatched, SimulationReasons.From(failed), Explain(failed, rule.When, client, at, bucket, words)),
        };
    }

    /// <summary>Says in a sentence why a condition did not hold.</summary>
    /// <param name="failed">The field on which the engine stopped.</param>
    /// <param name="when">The condition.</param>
    /// <param name="client">The simulated client.</param>
    /// <param name="at">The instant time windows are evaluated against.</param>
    /// <param name="bucket">The A/B bucket derived from the click identifier.</param>
    /// <param name="words">The vocabulary the explanation is written with.</param>
    /// <returns>The sentence.</returns>
    /// <remarks>
    /// Which field failed is decided by the engine's own check, <see cref="RoutingEngine.FirstFailingField"/>;
    /// this method only puts the answer into words. A condition field that is set while the
    /// client's counterpart is unknown never matches — a rule scoped to Slovakia must not fire for a
    /// client with no geo data — and the explanation says so in as many words.
    /// </remarks>
    private static string Explain(
        RuleConditionField failed,
        RuleCondition when,
        ClientContext client,
        DateTimeOffset at,
        short bucket,
        SimulationVocabulary words) => failed switch
        {
            RuleConditionField.Platform => SimulationVocabulary.Format(
                words.ReasonPlatform, PlatformNames.From(client.Platform), Join(when.Platform)),
            RuleConditionField.Country => SimulationVocabulary.Format(
                words.ReasonCountry, Named(client.Country, words), Join(when.Country)),
            RuleConditionField.Region => SimulationVocabulary.Format(
                words.ReasonRegion, Named(client.Region, words), Join(when.Region)),
            RuleConditionField.Language => SimulationVocabulary.Format(
                words.ReasonLanguage, Named(client.Language, words), Join(when.Language)),
            RuleConditionField.Channel => SimulationVocabulary.Format(
                words.ReasonChannel, ChannelNames.From(client.Channel), Join(when.Channel)),
            RuleConditionField.OsVersion => SimulationVocabulary.Format(
                words.ReasonOsVersion, Named(client.OsVersion, words)),
            RuleConditionField.AppVersion => SimulationVocabulary.Format(
                words.ReasonAppVersion, Named(client.AppVersion, words)),
            RuleConditionField.TimeWindow => SimulationVocabulary.Format(
                words.ReasonTimeWindow, at.ToString("O", CultureInfo.InvariantCulture)),
            RuleConditionField.Ab => SimulationVocabulary.Format(
                words.ReasonAbBucket, bucket.ToString(CultureInfo.InvariantCulture)),
            _ => throw new System.Diagnostics.UnreachableException(
                "The routing engine reported a condition field the simulator cannot explain."),
        };

    /// <summary>Renders a value of the client, cut to <see cref="MaxFactLength"/> characters.</summary>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <param name="words">The vocabulary, with the word for a value that the client does not have.</param>
    /// <returns>The text for a sentence.</returns>
    private static string Named(string? value, SimulationVocabulary words) =>
        ClippedText.Of(value, MaxFactLength) ?? words.Unknown;

    /// <summary>
    /// Renders the values a rule accepts as the engine reads them: trimmed, blank values left out.
    /// </summary>
    /// <param name="values">The values the rule lists.</param>
    /// <returns>The values, comma separated, or <c>""</c> when the rule lists only blank values.</returns>
    private static string Join(string[]? values)
    {
        List<string> kept = [];

        foreach (string value in values ?? [])
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                kept.Add(value.Trim());
            }
        }

        return kept.Count == 0 ? "\"\"" : string.Join(", ", kept);
    }

    /// <summary>Picks a plausible device class for a platform.</summary>
    /// <param name="platform">The platform.</param>
    /// <returns>The device class.</returns>
    private static DeviceClass DeviceClassFor(Platform platform) => platform switch
    {
        Platform.Ios or Platform.Android => DeviceClass.Phone,
        Platform.Desktop => DeviceClass.Desktop,
        _ => DeviceClass.Unknown,
    };

    /// <summary>Normalizes a version so that "18" and "18.0.0" compare equal.</summary>
    /// <param name="value">The version supplied.</param>
    /// <returns>The normalized version, or <see langword="null"/>.</returns>
    private static string? Normalize(string? value) =>
        VersionComparer.TryNormalize(value, out string normalized) ? normalized : null;

    /// <summary>Renders a consent mode as the name used on the wire.</summary>
    /// <param name="mode">The effective mode.</param>
    /// <returns>The name.</returns>
    private static string ConsentModeName(ConsentMode mode) => mode switch
    {
        ConsentMode.Full => "full",
        ConsentMode.AggregateOnly => "aggregate_only",
        _ => "off",
    };
}
