using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>A Dynamic Link as a link to create.</summary>
/// <param name="Link">The members of the link, by their wire names.</param>
/// <param name="NotImported">The fields whose value has no place in the link, in the order of the export guide.</param>
internal sealed record FirebaseMapping(JsonObject Link, IReadOnlyList<FirebaseField> NotImported);

/// <summary>
/// Turns a row of the Firebase Dynamic Links export into a link whose routing rules send each visitor where
/// Firebase sent them.
/// </summary>
/// <remarks>
/// <para>
/// An app gets the rule <c>app-ios</c> or <c>app-android</c>: with a fallback link <c>app_only</c> and that web
/// page, otherwise <c>app_or_store</c>. A fallback link never goes into <c>store_url</c>, because the edge adds
/// campaign parameters of the stores to it. The last rule sends every other client to the target URL.
/// </para>
/// <para>
/// The target URL is the desktop link when there is one: both are the web page for a client without an app.
/// Firebase sends a phone to the deep link and never to the desktop link, so a phone then needs a rule of its own.
/// </para>
/// </remarks>
internal static class FirebaseLinkMapper
{
    /// <summary>The id of the rule for iOS when the row names no iOS app.</summary>
    private const string IosWebRuleId = "ios-web";

    /// <summary>The id of the rule for Android when the row names no Android app.</summary>
    private const string AndroidWebRuleId = "android-web";

    /// <summary>The minimum version that Firebase writes for "every version".</summary>
    private const string AnyVersion = "0";

    /// <summary>Maps one row.</summary>
    /// <param name="source">A row that <see cref="FirebaseRow.IsUsable"/>.</param>
    /// <param name="iosApp">The registered app of the iOS bundle id, or <see langword="null"/>.</param>
    /// <param name="androidApp">The registered app of the Android package name, or <see langword="null"/>.</param>
    /// <param name="activateArchived">Whether an archived link is switched on.</param>
    /// <returns>The link and the fields without a place in it.</returns>
    public static FirebaseMapping Map(FirebaseRow source, AppResponse? iosApp, AppResponse? androidApp, bool activateArchived)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.IsUsable || source.DeepLink is not { } deepLinkUri || source[FirebaseField.DeepLink] is not { } deepLink)
        {
            throw new ArgumentException("The row cannot be used.", nameof(source));
        }

        // A desktop link that equals the deep link needs no rules of its own.
        string? desktop = source[FirebaseField.DesktopFallback] is { } page && page != deepLink ? page : null;
        string target = desktop ?? deepLink;
        string? ios = source[FirebaseField.IosBundleId];
        string? android = source[FirebaseField.AndroidPackage];

        // The App Store id of the link wins over the one of the registered app; the file is never corrected.
        string? appStorePage = source.AppStoreId is { } storeId ? AppStorePage(source, storeId)
            : iosApp is null ? null
            : AppRules.TryStoreUrl(iosApp);
        string? googlePlayPage = androidApp is not null ? AppRules.TryStoreUrl(androidApp)
            : android is null ? null
            : AppRules.GooglePlayPage(android);

        RoutingRule? iosRule = PlatformRule(
            AppInputs.Ios, ios, source[FirebaseField.IosFallback], appStorePage, deepLink, desktop, source.ForcedRedirect);
        RoutingRule? androidRule = PlatformRule(
            AppInputs.Android, android, source[FirebaseField.AndroidFallback], googlePlayPage, deepLink, desktop, skipInterstitial: false);
        RoutingRule[] rules = new[] { iosRule, androidRule }.OfType<RoutingRule>().ToArray();

        JsonObject link = new() { ["slug"] = source.Slug };
        Add(link, "title", source[FirebaseField.LinkName]);
        Add(link, "description", Description(source, desktop is null ? null : deepLink));
        Add(link, "target_url", target);
        Add(link, "deeplink_path", ios is null && android is null ? null : DeeplinkPath(deepLinkUri));
        if (rules.Length > 0)
        {
            link["routing_rules"] = JsonSerializer.SerializeToNode(AppRules.WithDefaultRule(rules, target), KyberwareJson.Default);
        }

        AddGroup(
            link,
            "og",
            source,
            ("title", FirebaseField.SocialTitle),
            ("description", FirebaseField.SocialDescription),
            ("image_url", FirebaseField.SocialImage));
        AddGroup(
            link,
            "utm",
            source,
            ("utm_source", FirebaseField.UtmSource),
            ("utm_medium", FirebaseField.UtmMedium),
            ("utm_campaign", FirebaseField.UtmCampaign),
            ("utm_term", FirebaseField.UtmTerm),
            ("utm_content", FirebaseField.UtmContent));
        if (source.Archived && !activateArchived)
        {
            link["is_active"] = false;
        }

        return new FirebaseMapping(link, NotImported(source, iosRule, iosApp is not null));
    }

    /// <summary>Whether an import made a link of the server from a row: the description starts with the old address.</summary>
    /// <param name="link">The link that has the slug of the row on the domain of the row.</param>
    /// <param name="source">The row.</param>
    /// <returns><see langword="true"/> when the link is the one of this Dynamic Link.</returns>
    public static bool IsMadeFrom(LinkResponse link, FirebaseRow source)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(source);

        string origin = Origin(source);
        return link.Description is { } text
            && (text.StartsWith(origin + ",", StringComparison.Ordinal) || text.StartsWith(origin + ".", StringComparison.Ordinal));
    }

    /// <summary>The rule for the visitors of one platform.</summary>
    /// <param name="platform">The platform.</param>
    /// <param name="app">The app of the row, or <see langword="null"/>.</param>
    /// <param name="fallback">The web page of the row for this platform, or <see langword="null"/>.</param>
    /// <param name="storePage">The store page of the app, or <see langword="null"/> when none is known.</param>
    /// <param name="deepLink">The deep link.</param>
    /// <param name="desktop">The desktop link that is the target URL, or <see langword="null"/> when the deep link is.</param>
    /// <param name="skipInterstitial">Whether a browser goes to the store without an interstitial.</param>
    /// <returns>The rule, or <see langword="null"/> when the default rule does the same.</returns>
    private static RoutingRule? PlatformRule(
        string platform,
        string? app,
        string? fallback,
        string? storePage,
        string deepLink,
        string? desktop,
        bool skipInterstitial)
    {
        bool ios = platform == AppInputs.Ios;
        string? page = fallback ?? (desktop is null ? null : deepLink);
        if (app is null)
        {
            return page is null
                ? null
                : Rule(ios ? IosWebRuleId : AndroidWebRuleId, new RuleAction { Action = RoutingActionKind.Web, Url = page });
        }

        return Rule(
            ios ? AppRules.IosRuleId : AppRules.AndroidRuleId,
            fallback is null && storePage is not null
                ? new RuleAction
                {
                    Action = RoutingActionKind.AppOrStore,
                    StoreUrl = storePage,
                    Interstitial = skipInterstitial ? InterstitialMode.Never : InterstitialMode.Auto,
                }
                : new RuleAction { Action = RoutingActionKind.AppOnly, Url = page });

        RoutingRule Rule(string id, RuleAction then) => new() { Id = id, When = new RuleCondition { Platform = [platform] }, Then = then };
    }

    /// <summary>The App Store page with the campaign parameters of the row.</summary>
    /// <param name="source">The row.</param>
    /// <param name="storeId">The digits of the App Store id.</param>
    /// <returns>The absolute URL.</returns>
    private static string AppStorePage(FirebaseRow source, string storeId)
    {
        (string Name, FirebaseField Field)[] parameters =
        [
            ("pt", FirebaseField.ItunesPt), ("at", FirebaseField.ItunesAt), ("ct", FirebaseField.ItunesCt), ("mt", FirebaseField.ItunesMt),
        ];
        string query = string.Join(
            '&',
            parameters.Where(parameter => source[parameter.Field] is not null)
                .Select(parameter => parameter.Name + "=" + Uri.EscapeDataString(source[parameter.Field]!)));
        return AppRules.AppStorePage(storeId) + (query.Length > 0 ? "?" + query : string.Empty);
    }

    /// <summary>The part of the deep link that the app gets.</summary>
    /// <param name="deepLink">The deep link.</param>
    /// <returns>The path with the query and the fragment, or <see langword="null"/> for the start page.</returns>
    /// <remarks>
    /// <see cref="Uri"/> escapes white space, backslashes and letters outside ASCII. The server refuses a path that
    /// holds <c>://</c> or starts with <c>//</c>, so both are escaped too; the app reads the same value.
    /// </remarks>
    private static string? DeeplinkPath(Uri deepLink)
    {
        string path = (deepLink.PathAndQuery + deepLink.Fragment).Replace("://", "%3A//", StringComparison.Ordinal);
        return path == "/" ? null
            : path.StartsWith("//", StringComparison.Ordinal) ? "/%2F" + path[2..]
            : path;
    }

    /// <summary>The internal description: the old address, when it was made, and the deep link when it is not the target URL.</summary>
    /// <param name="source">The row.</param>
    /// <param name="deepLink">The deep link to name, or <see langword="null"/>.</param>
    /// <returns>The description.</returns>
    private static string Description(FirebaseRow source, string? deepLink) =>
        Origin(source)
            + (source[FirebaseField.CreatedAt] is { } created ? ", created " + created : string.Empty) + "."
            + (deepLink is null ? string.Empty : " Deep link: " + deepLink + ".");

    /// <summary>The start of the description, by which <see cref="IsMadeFrom"/> knows the link again.</summary>
    /// <param name="source">The row.</param>
    /// <returns>The words with the old address.</returns>
    private static string Origin(FirebaseRow source) => "Firebase Dynamic Link " + source[FirebaseField.ShortLink];

    /// <summary>The fields whose value has no place in the link.</summary>
    /// <param name="source">The row.</param>
    /// <param name="iosRule">The rule for iOS, or <see langword="null"/>.</param>
    /// <param name="iosAppKnown">Whether the registered iOS app was found.</param>
    /// <returns>The fields, in the order of the export guide.</returns>
    /// <remarks>
    /// The URL scheme belongs to the app, so <see cref="FirebaseImport"/> compares it with the one of the registered
    /// app. When there is no app to compare it with, it is named here, or nobody would hear of it. Without an iOS app
    /// Firebase shows no preview page that a forced redirect could skip.
    /// </remarks>
    private static List<FirebaseField> NotImported(FirebaseRow source, RoutingRule? iosRule, bool iosAppKnown)
    {
        string? iosApp = source[FirebaseField.IosBundleId];
        bool storePage = iosRule?.Then.Action == RoutingActionKind.AppOrStore;
        return Enum.GetValues<FirebaseField>().Where(field => source[field] is { } value && !HasPlace(field, value)).ToList();

        bool HasPlace(FirebaseField field, string value) => field switch
        {
            FirebaseField.AndroidMinimumVersion or FirebaseField.IosMinimumVersion => value == AnyVersion,
            FirebaseField.IpadFallback => value == source[FirebaseField.IosFallback],
            FirebaseField.IpadBundleId => string.Equals(value, iosApp, StringComparison.OrdinalIgnoreCase),
            FirebaseField.IosCustomScheme => iosAppKnown,
            FirebaseField.ForcedRedirect => !source.ForcedRedirect || iosApp is null || storePage,
            FirebaseField.AppStoreId or FirebaseField.ItunesAt or FirebaseField.ItunesCt or FirebaseField.ItunesMt or FirebaseField.ItunesPt =>
                storePage && source.AppStoreId is not null,
            _ => true,
        };
    }

    /// <summary>Adds a member that has a value.</summary>
    /// <param name="link">The object.</param>
    /// <param name="name">The wire name.</param>
    /// <param name="value">The value, or <see langword="null"/> for none.</param>
    private static void Add(JsonObject link, string name, string? value)
    {
        if (value is not null)
        {
            link[name] = value;
        }
    }

    /// <summary>Adds an object with the fields that have a value, when there are any.</summary>
    /// <param name="link">The link.</param>
    /// <param name="name">The wire name of the object.</param>
    /// <param name="source">The row.</param>
    /// <param name="members">The wire names in the object and their fields.</param>
    private static void AddGroup(JsonObject link, string name, FirebaseRow source, params (string Name, FirebaseField Field)[] members)
    {
        JsonObject group = new();
        foreach ((string member, FirebaseField field) in members)
        {
            Add(group, member, source[field]);
        }

        if (group.Count > 0)
        {
            link[name] = group;
        }
    }
}
