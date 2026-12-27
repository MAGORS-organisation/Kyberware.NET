namespace Kyberware.Domain.Routing;

/// <summary>
/// The default <see cref="IRoutingEngine"/>: an ordered, first-match-wins evaluator over the rule set
/// with deterministic A/B bucketing and the per-client response shape mapping.
/// </summary>
public sealed class RoutingEngine : IRoutingEngine
{
    private const string ClickIdPlaceholder = "{click_id}";

    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the engine.
    /// </summary>
    /// <param name="timeProvider">
    /// Clock used for time-window predicates when the request itself does not carry a timestamp.
    /// Never <see cref="DateTime.UtcNow"/> — the clock has to be substitutable in tests and in the
    /// rule simulator.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    public RoutingEngine(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public RoutingDecision Evaluate(
        IReadOnlyList<RoutingRule> rules,
        ClientContext client,
        ConsentDecision consent,
        string clickId)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(consent);

        if (rules is null || rules.Count == 0)
        {
            return RoutingDecision.NotFound;
        }

        // The request's own arrival time is authoritative, so that a decision replayed from the click
        // stream and a decision made live for the same request agree. ClientContext.Empty and any
        // hand-built context without a timestamp fall back to the injected clock.
        DateTimeOffset now = client.ReceivedAt == default ? _timeProvider.GetUtcNow() : client.ReceivedAt;

        // Computed once per request: every rule's A/B split has to see the same bucket, otherwise a
        // client could slide between variants as it walks down the rule list.
        short bucket = ConsistentBucket.Of(clickId ?? string.Empty);

        for (int i = 0; i < rules.Count; i++)
        {
            RoutingRule rule = rules[i];

            if (rule is null || rule.Then is null)
            {
                continue;
            }

            if (FailingField(rule, client, now, bucket, out string? variant) != RuleConditionField.None)
            {
                continue;
            }

            return Build(rule, variant, bucket, client, consent);
        }

        return RoutingDecision.NotFound;
    }

    private static RoutingDecision Build(
        RoutingRule rule,
        string? variant,
        short bucket,
        ClientContext client,
        ConsentDecision consent) => new()
        {
            Kind = ResolveKind(rule.Then, client),
            MatchedRuleId = string.IsNullOrEmpty(rule.Id) ? string.Empty : rule.Id,
            Action = rule.Then.Action,
            DeeplinkPath = rule.Then.DeeplinkPath,
            WebUrl = rule.Then.Url,
            StoreUrl = rule.Then.StoreUrl,
            ReferrerTemplate = ApplyConsent(rule.Then.ReferrerTemplate, consent),
            Interstitial = rule.Then.Interstitial,
            AbVariant = variant,
            AbBucket = variant is null ? null : bucket,
        };

    /// <summary>
    /// Consent enters the pipeline here, not as a filter applied to the finished URL: if click-id
    /// linking is not permitted, every referrer pair carrying the click-id placeholder is dropped from
    /// the decision itself, so no downstream consumer — URL builder, interstitial, simulator — can emit
    /// it.
    /// </summary>
    private static string? ApplyConsent(string? template, ConsentDecision consent)
    {
        if (string.IsNullOrEmpty(template) || consent.AllowClickIdLinking)
        {
            return template;
        }

        string[] segments = template.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kept = new List<string>(segments.Length);

        foreach (string segment in segments)
        {
            if (!segment.Contains(ClickIdPlaceholder, StringComparison.OrdinalIgnoreCase))
            {
                kept.Add(segment);
            }
        }

        return kept.Count == 0 ? null : string.Join('&', kept);
    }

    /// <summary>
    /// Maps the declared action onto the response class.
    /// </summary>
    private static DecisionKind ResolveKind(RuleAction action, ClientContext client) => action.Action switch
    {
        RoutingActionKind.Web => DecisionKind.Web,
        RoutingActionKind.StoreOnly => DecisionKind.Store,
        RoutingActionKind.AppOnly => DecisionKind.AppDirect,
        RoutingActionKind.Block => DecisionKind.Blocked,
        RoutingActionKind.AppOrStore => ResolveAppOrStore(action.Interstitial, client),

        // An action value outside the enum can only come from hand-edited data. Serving the web
        // fallback is the safe default: it never opens an application and never blocks a real user.
        _ => DecisionKind.Web,
    };

    private static DecisionKind ResolveAppOrStore(InterstitialMode mode, ClientContext client)
    {
        // An in-app webview only surfaces a Universal/App Link on a real tap, so it always gets the
        // interstitial — InterstitialMode.Never cannot switch that off.
        if (ChannelNames.IsInAppWebView(client.Channel) || mode == InterstitialMode.Always)
        {
            return DecisionKind.Interstitial;
        }

        if (mode == InterstitialMode.Never)
        {
            return DecisionKind.Store;
        }

        return client.Platform is Platform.Ios or Platform.Android
            ? DecisionKind.Interstitial
            : DecisionKind.Web;
    }

    /// <summary>
    /// Checks the condition of one rule exactly as <see cref="Evaluate"/> does and names the first field that
    /// does not hold.
    /// </summary>
    /// <param name="rule">The rule. Its action counts too: a rule that blocks applies without an unknown condition.</param>
    /// <param name="client">The classified client.</param>
    /// <param name="now">
    /// The instant time windows are evaluated against. <see cref="Evaluate"/> uses
    /// <see cref="ClientContext.ReceivedAt"/>, or the engine's clock when that is unset.
    /// </param>
    /// <param name="bucket">The A/B bucket, <see cref="ConsistentBucket.Of(string)"/> of the click identifier.</param>
    /// <param name="variant">
    /// The A/B variant the bucket selected when the condition declares a split and every field held;
    /// otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// The first field, in evaluation order, whose check failed, or <see cref="RuleConditionField.None"/>
    /// when the condition holds or the rule has none.
    /// </returns>
    /// <remarks>
    /// This is the engine's own check, not a copy of it: the rule simulator explains a decision with it,
    /// so the explanation compares values exactly as the edge does (trimmed candidates, blank candidates
    /// skipped, languages compared by primary subtag cut at <c>-</c> or <c>_</c> on both sides) and stops
    /// on the same field.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="rule"/> or <paramref name="client"/> is <see langword="null"/>.
    /// </exception>
    public static RuleConditionField FirstFailingField(
        RoutingRule rule,
        ClientContext client,
        DateTimeOffset now,
        short bucket,
        out string? variant)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(client);

        return FailingField(rule, client, now, bucket, out variant);
    }

    /// <summary>
    /// The condition check behind <see cref="Evaluate"/> and <see cref="FirstFailingField"/>, without the
    /// argument checks the hot path does not need.
    /// </summary>
    private static RuleConditionField FailingField(
        RoutingRule rule,
        ClientContext client,
        DateTimeOffset now,
        short bucket,
        out string? variant)
    {
        variant = null;

        // A rule without a condition is the default rule: it matches everything.
        if (rule.When is not { } when)
        {
            return RuleConditionField.None;
        }

        if (when.Platform is { Length: > 0 } platforms && !ContainsValue(platforms, PlatformNames.From(client.Platform)))
        {
            return RuleConditionField.Platform;
        }

        if (when.Country is { Length: > 0 } countries && !ContainsValue(countries, client.Country))
        {
            return RuleConditionField.Country;
        }

        if (when.Region is { Length: > 0 } regions && !ContainsValue(regions, client.Region))
        {
            return RuleConditionField.Region;
        }

        if (when.Language is { Length: > 0 } languages && !ContainsLanguage(languages, client.Language))
        {
            return RuleConditionField.Language;
        }

        if (when.Channel is { Length: > 0 } channels && !ContainsValue(channels, ChannelNames.From(client.Channel)))
        {
            return RuleConditionField.Channel;
        }

        if (when.OsVersion is { } osVersion && !osVersion.Matches(client.OsVersion))
        {
            return RuleConditionField.OsVersion;
        }

        if (when.AppVersion is { } appVersion && !appVersion.Matches(client.AppVersion))
        {
            return RuleConditionField.AppVersion;
        }

        if (when.TimeWindow is { } window && !window.Matches(now))
        {
            return RuleConditionField.TimeWindow;
        }

        if (when.Ab is { Length: > 0 } ab && !TryPickVariant(ab, bucket, out variant))
        {
            return RuleConditionField.Ab;
        }

        // A later release stored this rule. Without its condition, the rule would send clients to a target that is meant for
        // others. A rule that blocks applies without it, because nobody may get through who must be blocked.
        if (when.Unknown is { Count: > 0 } && rule.Then is not { Action: RoutingActionKind.Block })
        {
            variant = null;
            return RuleConditionField.Unknown;
        }

        return RuleConditionField.None;
    }

    /// <summary>
    /// Walks the variants as consecutive percentage ranges over 0..99 and returns the one whose
    /// cumulative range contains the bucket. A bucket beyond the accumulated total does not match,
    /// which lets an author run a rule at, say, 20 % of traffic and let the rest fall through.
    /// </summary>
    private static bool TryPickVariant(AbVariant[] variants, short bucket, out string? variant)
    {
        int cumulative = 0;

        foreach (AbVariant candidate in variants)
        {
            if (candidate is null || candidate.Percent <= 0)
            {
                continue;
            }

            cumulative += candidate.Percent;

            if (bucket < cumulative)
            {
                variant = candidate.Variant;
                return true;
            }
        }

        variant = null;
        return false;
    }

    /// <summary>
    /// OR-semantics membership test. A condition field that is set but whose client-side counterpart is
    /// unknown can never match: a rule scoped to Slovakia must not fire for a client with no geo data.
    /// </summary>
    private static bool ContainsValue(string[] candidates, string? actual)
    {
        if (string.IsNullOrEmpty(actual))
        {
            return false;
        }

        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate)
                && string.Equals(candidate.Trim(), actual, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Language matching compares primary subtags only, on both sides: a rule listing <c>"sk"</c> matches
    /// a client announcing <c>sk-SK</c>, and a rule sloppily written as <c>"sk-SK"</c> still matches
    /// a client announcing <c>sk</c>.
    /// </summary>
    private static bool ContainsLanguage(string[] candidates, string? actual)
    {
        ReadOnlySpan<char> actualPrimary = PrimarySubtag(actual);

        if (actualPrimary.IsEmpty)
        {
            return false;
        }

        foreach (string candidate in candidates)
        {
            ReadOnlySpan<char> candidatePrimary = PrimarySubtag(candidate);

            if (!candidatePrimary.IsEmpty
                && candidatePrimary.Equals(actualPrimary, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static ReadOnlySpan<char> PrimarySubtag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return [];
        }

        ReadOnlySpan<char> span = tag.AsSpan().Trim();
        int separator = span.IndexOfAny('-', '_');

        return separator < 0 ? span : span[..separator];
    }
}
