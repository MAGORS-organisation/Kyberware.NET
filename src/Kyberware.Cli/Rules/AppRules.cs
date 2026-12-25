using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// The rules that <c>--app</c> builds (§3.4): one <c>app_or_store</c> rule per platform that opens
/// the registered app or sends the visitor to its store page, merged into a link's rules.
/// </summary>
internal static class AppRules
{
    /// <summary>The id of the rule for the iOS app.</summary>
    public const string IosRuleId = "app-ios";

    /// <summary>The id of the rule for the Android app.</summary>
    public const string AndroidRuleId = "app-android";

    /// <summary>The id of the default rule that follows the app rules: a web rule to the target URL without a condition.</summary>
    public const string DefaultRuleId = "default";

    /// <summary>The platform name of iOS apps.</summary>
    private const string Ios = AppInputs.Ios;

    /// <summary>The platform name of Android apps.</summary>
    private const string Android = AppInputs.Android;

    /// <summary>Builds the rule for one app.</summary>
    /// <param name="app">The registered app.</param>
    /// <returns>
    /// <c>{id: app-ios|app-android, when: {platform: [ios|android]}, then: {action: app_or_store, store_url}}</c>.
    /// </returns>
    /// <exception cref="CliException">When the app has no store URL (see <see cref="StoreUrl(AppResponse)"/>).</exception>
    public static RoutingRule Build(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        string platform = PlatformOf(app);
        return new RoutingRule
        {
            Id = platform == Ios ? IosRuleId : AndroidRuleId,
            When = new RuleCondition { Platform = [platform] },
            Then = new RuleAction { Action = RoutingActionKind.AppOrStore, StoreUrl = StoreUrl(app) },
        };
    }

    /// <summary>
    /// The store page of an app: its <c>store_url</c> when set; for iOS with a numeric
    /// <c>store_id</c> (<c>123456789</c> or <c>id123456789</c>, read by
    /// <see cref="AppInputs.NumericAppStoreId"/>) the App Store page; for Android the Google Play page of
    /// its package name.
    /// </summary>
    /// <param name="app">The registered app.</param>
    /// <returns>The absolute store URL.</returns>
    /// <exception cref="CliException">
    /// Exit 5 for an iOS app with neither a store URL nor a numeric store id.
    /// </exception>
    public static string StoreUrl(AppResponse app) =>
        TryStoreUrl(app) ?? throw new CliException(
            "The iOS app " + app.BundleId + " has no store URL, so a rule cannot send visitors to the App Store.",
            ExitCodes.InvalidData,
            "Set its store URL with `kyberware apps edit " + app.Id.ToString("D", CultureInfo.InvariantCulture) + " --store-url <url>`.");

    /// <summary>The store page of an app as <see cref="StoreUrl(AppResponse)"/> finds it, without a failure.</summary>
    /// <param name="app">The registered app.</param>
    /// <returns>The absolute store URL, or <see langword="null"/> for an iOS app with neither a store URL nor a numeric store id.</returns>
    public static string? TryStoreUrl(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!string.IsNullOrWhiteSpace(app.StoreUrl))
        {
            return app.StoreUrl.Trim();
        }

        if (PlatformOf(app) == Android)
        {
            return GooglePlayPage(app.BundleId.Trim());
        }

        return AppInputs.NumericAppStoreId(app.StoreId) is string storeId ? AppStorePage(storeId) : null;
    }

    /// <summary>The App Store page of an app.</summary>
    /// <param name="storeId">The digits of its App Store id (<see cref="AppInputs.NumericAppStoreId"/>).</param>
    /// <returns>The absolute URL.</returns>
    public static string AppStorePage(string storeId) => "https://apps.apple.com/app/id" + storeId;

    /// <summary>The Google Play page of an app.</summary>
    /// <param name="packageName">Its package name.</param>
    /// <returns>The absolute URL.</returns>
    public static string GooglePlayPage(string packageName) =>
        "https://play.google.com/store/apps/details?id=" + Uri.EscapeDataString(packageName);

    /// <summary>Builds the rules for the apps of one <c>--app</c> list, iOS first.</summary>
    /// <param name="apps">The apps; the same app given twice counts once.</param>
    /// <returns>At most one rule per platform.</returns>
    /// <exception cref="CliException">
    /// Exit 2 when two apps of one platform are given: a link can send the visitors of a platform to
    /// only one app.
    /// </exception>
    public static IReadOnlyList<RoutingRule> BuildAll(IReadOnlyList<AppResponse> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);

        AppResponse? ios = null;
        AppResponse? android = null;
        foreach (AppResponse app in apps.DistinctBy(candidate => candidate.Id))
        {
            if (PlatformOf(app) == Ios)
            {
                ios = ios is null ? app : throw TwoApps("iOS", ios, app);
            }
            else
            {
                android = android is null ? app : throw TwoApps("Android", android, app);
            }
        }

        List<RoutingRule> rules = [];
        if (ios is not null)
        {
            rules.Add(Build(ios));
        }

        if (android is not null)
        {
            rules.Add(Build(android));
        }

        return rules;
    }

    /// <summary>
    /// The rules of a link that opens apps: the app rules, then the default rule
    /// <c>{"id":"default","then":{"action":"web","url":&lt;target&gt;}}</c>, which sends every other
    /// client to the target URL and which a later <c>--target-url</c> change moves along.
    /// </summary>
    /// <param name="appRules">The app rules, normally from <see cref="BuildAll(IReadOnlyList{AppResponse})"/>.</param>
    /// <param name="target">The target URL of the link.</param>
    /// <returns>The app rules followed by the default rule.</returns>
    public static IReadOnlyList<RoutingRule> WithDefaultRule(IReadOnlyList<RoutingRule> appRules, string target)
    {
        ArgumentNullException.ThrowIfNull(appRules);
        ArgumentNullException.ThrowIfNull(target);

        return
        [
            .. appRules,
            new RoutingRule
            {
                Id = DefaultRuleId,
                Then = new RuleAction { Action = RoutingActionKind.Web, Url = target },
            },
        ];
    }

    /// <summary>
    /// Merges built app rules into a link's rules: a built rule whose id exists replaces that rule
    /// where it is, so the user's order stays; the others go on top, in the order given.
    /// </summary>
    /// <param name="existing">The link's rules.</param>
    /// <param name="built">The rules from <see cref="BuildAll(IReadOnlyList{AppResponse})"/>.</param>
    /// <returns>The merged rules.</returns>
    public static IReadOnlyList<RoutingRule> Merge(IReadOnlyList<RoutingRule> existing, IReadOnlyList<RoutingRule> built)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(built);

        List<RoutingRule> merged = [.. existing];
        List<RoutingRule> added = [];
        foreach (RoutingRule rule in built)
        {
            int index = merged.FindIndex(candidate => string.Equals(candidate.Id, rule.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                merged[index] = rule;
            }
            else
            {
                added.Add(rule);
            }
        }

        merged.InsertRange(0, added);
        return merged;
    }

    /// <summary>
    /// Moves the rules that follow the link's target to a new target, as the server does for a
    /// <c>target_url</c> change sent without rules: every rule with no <c>when</c>, action
    /// <c>web</c> and a <c>url</c> equal to the previous target (both trimmed, ordinal).
    /// </summary>
    /// <param name="rules">The rules to send.</param>
    /// <param name="previousTarget">The link's target URL before the change.</param>
    /// <param name="target">The new target URL.</param>
    /// <returns>The rules with those URLs replaced; the other rules unchanged.</returns>
    public static IReadOnlyList<RoutingRule> Retarget(IReadOnlyList<RoutingRule> rules, string previousTarget, string target)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(previousTarget);
        ArgumentNullException.ThrowIfNull(target);

        string previous = previousTarget.Trim();
        List<RoutingRule> result = [];
        foreach (RoutingRule rule in rules)
        {
            bool follows = rule.When is null
                && rule.Then is { Action: RoutingActionKind.Web, Url: { } url }
                && string.Equals(url.Trim(), previous, StringComparison.Ordinal);
            result.Add(follows ? rule with { Then = rule.Then with { Url = target } } : rule);
        }

        return result;
    }

    /// <summary>The platform of an app: <c>ios</c> or <c>android</c>.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The platform name.</returns>
    /// <exception cref="CliException">Exit 5 for an app of another platform, which no rule can open.</exception>
    private static string PlatformOf(AppResponse app)
    {
        string platform = (app.Platform ?? string.Empty).Trim().ToLowerInvariant();
        if (platform is Ios or Android)
        {
            return platform;
        }

        throw new CliException(
            "The app " + app.BundleId + " is registered for the platform \"" + platform + "\", so a rule cannot open it.",
            ExitCodes.InvalidData);
    }

    /// <summary>The error for two apps of one platform.</summary>
    /// <param name="platform">The platform as shown: <c>iOS</c> or <c>Android</c>.</param>
    /// <param name="first">The first app.</param>
    /// <param name="second">The second app.</param>
    /// <returns>The exception.</returns>
    private static CliException TwoApps(string platform, AppResponse first, AppResponse second) =>
        new(
            "Two " + platform + " apps were given (" + first.BundleId + ", " + second.BundleId + "); a link can send "
                + platform + " visitors to only one app.",
            ExitCodes.Usage);
}
