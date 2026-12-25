using System.Globalization;

using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Apps;

/// <summary>
/// How an app is shown: its platform name, its title, the reference a suggested command names it by,
/// its Apple app id and its store page.
/// </summary>
internal static class AppDisplay
{
    /// <summary>
    /// What <see cref="StoreText"/> and <see cref="StoreState"/> show for an app without a store URL whose
    /// store URL the CLI cannot derive: an iOS app without a numeric App Store id, or an unknown platform.
    /// </summary>
    public const string Missing = "missing";

    /// <summary>What <see cref="StoreText"/> appends to a store URL the CLI derived rather than read.</summary>
    public const string DerivedSuffix = " (derived)";

    /// <summary>What <see cref="StoreState"/> shows for an app whose <c>store_url</c> is set.</summary>
    public const string StoreSet = "set";

    /// <summary>What <see cref="StoreState"/> shows for an app whose store URL the CLI derives.</summary>
    public const string StoreDerived = "derived";

    /// <summary>The platform as people write it: <c>ios</c> → <c>iOS</c>, <c>android</c> → <c>Android</c> (any case).</summary>
    /// <param name="platform">The platform as the server sent it.</param>
    /// <returns>The display name; any other platform as sent.</returns>
    public static string PlatformName(string platform)
    {
        ArgumentNullException.ThrowIfNull(platform);

        return Normalize(platform) switch
        {
            AppInputs.Ios => "iOS",
            AppInputs.Android => "Android",
            _ => platform,
        };
    }

    /// <summary>
    /// The title of an app in sentences, questions and details: <c>iOS · com.example.shop</c>. The bundle
    /// id goes through <c>TerminalText.Reveal</c>, so an invisible or direction-changing character
    /// the server stored shows as U+FFFD.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <returns>The title.</returns>
    public static string Title(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return PlatformName(app.Platform ?? string.Empty) + " · " + TerminalText.Reveal(app.BundleId ?? string.Empty);
    }

    /// <summary>
    /// How a suggested command names an app. The bundle id when it follows the
    /// <see cref="AppInputs.IsBundleId"/> grammar of the app's platform and no other app of the workspace
    /// has the same bundle id ignoring case; <c>&lt;platform&gt;:&lt;bundle id&gt;</c> when it follows the
    /// grammar and only apps of the other platform share it, or when the app list is unknown; otherwise
    /// the app id. The server stores any bundle id, so a copied command never carries shell syntax.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="all">Every app of the workspace, or <see langword="null"/> when the list is unknown.</param>
    /// <returns>The reference, for example <c>com.example.shop</c>, <c>ios:com.example.shop</c> or an id in the <c>D</c> format.</returns>
    public static string Reference(AppResponse app, IReadOnlyList<AppResponse>? all)
    {
        ArgumentNullException.ThrowIfNull(app);

        string id = app.Id.ToString("D", CultureInfo.InvariantCulture);
        string platform = Normalize(app.Platform ?? string.Empty);
        string bundleId = app.BundleId ?? string.Empty;
        if (platform is not (AppInputs.Ios or AppInputs.Android) || !AppInputs.IsBundleId(bundleId, platform))
        {
            return id;
        }

        string prefixed = platform + ":" + bundleId;
        if (all is null)
        {
            return prefixed;
        }

        bool samePlatform = false;
        bool otherPlatform = false;
        foreach (AppResponse other in all)
        {
            if (other.Id == app.Id || !string.Equals(other.BundleId, bundleId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(Normalize(other.Platform ?? string.Empty), platform, StringComparison.Ordinal))
            {
                samePlatform = true;
            }
            else
            {
                otherPlatform = true;
            }
        }

        return samePlatform ? id : otherPlatform ? prefixed : bundleId;
    }

    /// <summary>The warning for an app that the domain of a link does not open, with the command that pairs them.</summary>
    /// <param name="app">The app.</param>
    /// <param name="domain">The host of the domain, or its id when the host is unknown.</param>
    /// <returns>The warning.</returns>
    public static string NotPairedWarning(AppResponse app, string domain)
    {
        ArgumentNullException.ThrowIfNull(app);

        return "App " + TerminalText.Reveal(app.BundleId) + " (" + app.Platform + ") is not paired with " + domain
            + ", so that domain does not open it. Pair them with `kyberware apps edit " + Reference(app, null)
            + " --add-domain " + domain + "`.";
    }

    /// <summary>The Apple app id an association file publishes: <c>&lt;team id&gt;.&lt;bundle id&gt;</c>.</summary>
    /// <param name="app">The app.</param>
    /// <returns>For example <c>ABCDE12345.com.example.shop</c>; <see langword="null"/> for an Android app or an iOS app without a team id.</returns>
    public static string? AppleAppId(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return Normalize(app.Platform ?? string.Empty) == AppInputs.Ios && !string.IsNullOrWhiteSpace(app.TeamId)
            ? app.TeamId.Trim() + "." + app.BundleId
            : null;
    }

    /// <summary>
    /// The store page of an app as details and checks show it: its <c>store_url</c>; else the URL
    /// <see cref="AppRules.StoreUrl"/> derives followed by <see cref="DerivedSuffix"/> (the Google Play page
    /// of an Android app, the App Store page of an iOS app with a numeric App Store id); else
    /// <see cref="Missing"/>.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <returns>The store text.</returns>
    public static string StoreText(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!string.IsNullOrWhiteSpace(app.StoreUrl))
        {
            return app.StoreUrl.Trim();
        }

        return IsDerivable(app) ? AppRules.StoreUrl(app) + DerivedSuffix : Missing;
    }

    /// <summary>
    /// The store page of an app in one word, for the <c>Store</c> column of <c>kyberware apps list</c>, where
    /// a whole URL would make the table wider than a terminal: <see cref="StoreSet"/> when the app has a
    /// <c>store_url</c>; <see cref="StoreDerived"/> when <see cref="StoreText"/> shows a derived URL;
    /// <see cref="Missing"/> when <see cref="StoreText"/> is <see cref="Missing"/>.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <returns><c>set</c>, <c>derived</c> or <c>missing</c>.</returns>
    public static string StoreState(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!string.IsNullOrWhiteSpace(app.StoreUrl))
        {
            return StoreSet;
        }

        return IsDerivable(app) ? StoreDerived : Missing;
    }

    /// <summary>
    /// Whether the CLI derives a store page for an app without a <c>store_url</c>: the Google Play page of
    /// an Android app, the App Store page of an iOS app with a numeric App Store id.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <returns><see langword="true"/> when <see cref="AppRules.StoreUrl"/> derives a URL for the app.</returns>
    private static bool IsDerivable(AppResponse app)
    {
        string platform = Normalize(app.Platform ?? string.Empty);
        return platform == AppInputs.Android
            || (platform == AppInputs.Ios && AppInputs.NumericAppStoreId(app.StoreId) is not null);
    }

    /// <summary>A platform name trimmed and in lower case.</summary>
    /// <param name="platform">The platform.</param>
    /// <returns>The normalized name.</returns>
    private static string Normalize(string platform) => platform.Trim().ToLowerInvariant();
}
