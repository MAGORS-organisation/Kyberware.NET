namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// The questions <c>kyberware setup</c> asks, word for word (part 6 spec §1.22). They are plain text:
/// the prompt escapes them, and a value from the server in them (a host, an app title) is shown as
/// it is.
/// </summary>
internal static class SetupQuestions
{
    /// <summary>The domain step, in a workspace without a domain: the host to add.</summary>
    public const string Domain = "Domain for your short links, for example go.example.com:";

    /// <summary>The DNS step: whether to check for the DNS ownership record now.</summary>
    public const string CheckRecord = "Publish the record at your DNS provider first. Check for it now?";

    /// <summary>The DNS step, after a check that did not find the record: whether to keep checking.</summary>
    public const string KeepChecking = "Keep checking every 30 seconds for up to 10 minutes?";

    /// <summary>The app step, in a workspace without an app: whether to add one.</summary>
    public const string AddApp = "Add your mobile app now? Links can then open it on phones.";

    /// <summary>The app step: the platform of the app to add.</summary>
    public const string Platform = "Platform, ios or android:";

    /// <summary>The app step: the bundle id of an iOS app.</summary>
    public const string BundleId = "Bundle id, for example com.example.shop:";

    /// <summary>The app step: the Apple team id of an iOS app.</summary>
    public const string TeamId = "Apple team id, 10 letters and digits (developer.apple.com, Membership):";

    /// <summary>The app step: the App Store id of an iOS app, which may be left out.</summary>
    public const string AppStoreId = "App Store id, the digits after \"id\" in its App Store address (Enter to skip):";

    /// <summary>The app step: the package name of an Android app.</summary>
    public const string PackageName = "Package name, for example com.example.shop:";

    /// <summary>The app step: the signing certificate fingerprint of an Android app, which may be left out.</summary>
    public const string Fingerprint =
        "SHA-256 fingerprint of the app signing key, from Play Console under Protected with Play, Play app signing (Enter to skip):";

    /// <summary>The app step, after an app was added: whether to add another one.</summary>
    public const string AnotherApp = "Add another app, for example for the other platform?";

    /// <summary>The link step, in a workspace without a link: whether to create one.</summary>
    public const string CreateLink = "Create your first short link now?";

    /// <summary>The link step: the target URL of the link.</summary>
    public const string TargetUrl = "Target URL, where the link sends people, for example https://example.com/page:";

    /// <summary>The link step, when the workspace has apps: whether the link opens them.</summary>
    public const string OpenApp = "Open your app on phones that have it?";

    /// <summary>The domain step, when several domains exist and none is the default: which one becomes it.</summary>
    /// <param name="hosts">The hosts of the domains, in list order.</param>
    /// <returns>For example <c>Which one should new links use? (go.example.com, links.example.org):</c>.</returns>
    public static string DefaultDomain(IEnumerable<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        return "Which one should new links use? (" + string.Join(", ", hosts) + "):";
    }

    /// <summary>The domain step, for a domain that is switched off: whether to switch it on.</summary>
    /// <param name="host">The host of the domain.</param>
    /// <returns>The question.</returns>
    public static string SwitchOn(string host) => host + " is switched off, so its links answer 404. Switch it on?";

    /// <summary>The DNS step, for an active domain not checked yet or that failed: whether to check it now.</summary>
    /// <param name="host">The host of the domain.</param>
    /// <returns>The question.</returns>
    public static string CheckHttps(string host) => "Check https://" + host + " and its app association files now?";

    /// <summary>The app step, after an app was added or paired: whether to check the association files.</summary>
    /// <param name="host">The host of the domain.</param>
    /// <returns>The question.</returns>
    public static string CheckAppFiles(string host) => "Check the app association files on " + host + " now?";

    /// <summary>The app step, for the apps of platforms that have none paired with the domain: whether to pair them.</summary>
    /// <param name="titles">The titles of the apps, for example <c>Android · com.example.shop</c>.</param>
    /// <param name="host">The host of the domain.</param>
    /// <returns>The question.</returns>
    public static string Pair(IEnumerable<string> titles, string host)
    {
        ArgumentNullException.ThrowIfNull(titles);
        return "Pair " + string.Join(" and ", titles) + " with " + host + ", so links on " + host + " open them?";
    }

    /// <summary>The link step: the slug of the link, which may be left out.</summary>
    /// <param name="host">The host of the domain the link is created on.</param>
    /// <returns>The question.</returns>
    public static string Slug(string host) => "Slug, the part after " + host + "/ (Enter for a generated one):";

    /// <summary>The SDK key step: whether to create a key for an app.</summary>
    /// <param name="title">The title of the app, for example <c>iOS · com.example.shop</c>.</param>
    /// <returns>The question.</returns>
    public static string CreateSdkKey(string title) => "Create an SDK key for " + title + "? The Kyberware SDK in your app needs it.";
}
