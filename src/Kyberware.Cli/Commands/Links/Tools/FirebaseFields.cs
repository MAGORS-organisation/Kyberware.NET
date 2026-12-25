using Kyberware.Cli.Output;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>The fields of the Firebase Dynamic Links export, in the order of Google's export guide.</summary>
internal enum FirebaseField
{
    /// <summary>The Dynamic Link itself.</summary>
    ShortLink,

    /// <summary>The address the app opens and a browser shows.</summary>
    DeepLink,

    /// <summary>The Android app that opens the link.</summary>
    AndroidPackage,

    /// <summary>The web page on Android when the app is not installed.</summary>
    AndroidFallback,

    /// <summary>The oldest version code of the Android app that opens the link.</summary>
    AndroidMinimumVersion,

    /// <summary>The iOS app that opens the link.</summary>
    IosBundleId,

    /// <summary>The web page on iOS when the app is not installed.</summary>
    IosFallback,

    /// <summary>The URL scheme of the iOS app.</summary>
    IosCustomScheme,

    /// <summary>The web page on an iPad when the app is not installed.</summary>
    IpadFallback,

    /// <summary>The app that opens the link on an iPad.</summary>
    IpadBundleId,

    /// <summary>The App Store id of the iOS app.</summary>
    AppStoreId,

    /// <summary>The oldest version of the iOS app that opens the link.</summary>
    IosMinimumVersion,

    /// <summary>Whether iOS shows no preview page before the app or the store.</summary>
    ForcedRedirect,

    /// <summary>The web page on every other platform.</summary>
    DesktopFallback,

    /// <summary>The title in link previews.</summary>
    SocialTitle,

    /// <summary>The description in link previews.</summary>
    SocialDescription,

    /// <summary>The image in link previews.</summary>
    SocialImage,

    /// <summary><c>utm_source</c>.</summary>
    UtmSource,

    /// <summary><c>utm_medium</c>.</summary>
    UtmMedium,

    /// <summary><c>utm_campaign</c>.</summary>
    UtmCampaign,

    /// <summary><c>utm_term</c>.</summary>
    UtmTerm,

    /// <summary><c>utm_content</c>.</summary>
    UtmContent,

    /// <summary>The affiliate token of the App Store address.</summary>
    ItunesAt,

    /// <summary>The campaign token of the App Store address.</summary>
    ItunesCt,

    /// <summary>The media type of the App Store address.</summary>
    ItunesMt,

    /// <summary>The provider token of the App Store address.</summary>
    ItunesPt,

    /// <summary>Whether the link is archived in the Firebase console.</summary>
    Archived,

    /// <summary>The name of the link in the Firebase console.</summary>
    LinkName,

    /// <summary>When the link was made.</summary>
    CreatedAt,
}

/// <summary>
/// The names of the fields: the label of Google's export guide and, where a field has one, the parameter of
/// a Dynamic Link in brackets, for example <c>Deep link (link)</c>.
/// </summary>
/// <remarks>
/// The guide shows no header row, so a column is found by its documented name, by the label alone or by the
/// parameter alone, in any case and with any punctuation. All these names are different, so none is guessed.
/// </remarks>
internal static class FirebaseFields
{
    /// <summary>The name in the guide and the parameter of every field, in the order of <see cref="FirebaseField"/>.</summary>
    private static readonly (string Name, string? Parameter)[] Documented =
    [
        ("Short link", null),
        ("Deep link (link)", "link"),
        ("Android package name (apn)", "apn"),
        ("Android fallback link (afl)", "afl"),
        ("Android minimum package version code (amv)", "amv"),
        ("iOS bundle ID (ibi)", "ibi"),
        ("iOS fallback link (ifl)", "ifl"),
        ("iOS custom scheme (ius)", "ius"),
        ("iOS iPad fallback link (ipfl)", "ipfl"),
        ("iOS iPad bundle ID (ipbi)", "ipbi"),
        ("iOS app store ID (isi)", "isi"),
        ("iOS minimum version (imv)", "imv"),
        ("Enable forced redirect? (efr)", "efr"),
        ("Desktop fallback link (ofl)", "ofl"),
        ("Social title (st)", "st"),
        ("Social description (sd)", "sd"),
        ("Social image link (si)", "si"),
        ("UTM source (utm_source)", "utm_source"),
        ("UTM medium (utm_medium)", "utm_medium"),
        ("UTM campaign (utm_campaign)", "utm_campaign"),
        ("UTM term (utm_term)", "utm_term"),
        ("UTM content (utm_content)", "utm_content"),
        ("iTunes connect at", "at"),
        ("iTunes connect ct", "ct"),
        ("iTunes connect mt", "mt"),
        ("iTunes connect pt", "pt"),
        ("Archived?", null),
        ("Link name", null),
        ("Creation timestamp", null),
    ];

    /// <summary>The fields by the key of their label, the name without the brackets.</summary>
    private static readonly Dictionary<string, FirebaseField> ByLabel = Index(field => field.Name.Split(" (")[0]);

    /// <summary>The fields by the key of their parameter.</summary>
    private static readonly Dictionary<string, FirebaseField> ByParameter = Index(field => field.Parameter);

    /// <summary>The name of a field as the export guide writes it.</summary>
    /// <param name="field">The field.</param>
    /// <returns>For example <c>Deep link (link)</c>, <c>iTunes connect at</c> or <c>Archived?</c>.</returns>
    public static string Name(FirebaseField field) => Documented[(int)field].Name;

    /// <summary>Finds the field that a column of the header row names.</summary>
    /// <param name="header">The name in the header row.</param>
    /// <param name="field">The field when there is one.</param>
    /// <returns><see langword="false"/> for a name the guide does not list.</returns>
    /// <remarks>With text in brackets at the end the parameter decides, so that a translated label does not matter.</remarks>
    /// <exception cref="CliException">
    /// The label and the parameter belong to two fields (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static bool TryMatch(string header, out FirebaseField field)
    {
        ArgumentNullException.ThrowIfNull(header);

        string name = header.Trim();
        int bracket = name.EndsWith(')') ? name.LastIndexOf('(') : -1;
        if (bracket < 0)
        {
            return ByLabel.TryGetValue(Key(name), out field) || ByParameter.TryGetValue(Key(name), out field);
        }

        if (!ByParameter.TryGetValue(Key(name[bracket..]), out field))
        {
            return false;
        }

        if (ByLabel.TryGetValue(Key(name[..bracket]), out FirebaseField labelled) && labelled != field)
        {
            throw new CliException(
                "The column \"" + TerminalText.Reveal(name) + "\" names two fields, " + Name(labelled) + " and " + Name(field) + ".",
                ExitCodes.Usage);
        }

        return true;
    }

    /// <summary>The letters and digits of a name in lower case, which is what names are compared by.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The key.</returns>
    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The fields by the key of one of their names.</summary>
    /// <param name="part">Reads the name; <see langword="null"/> when the field has none.</param>
    /// <returns>The index.</returns>
    private static Dictionary<string, FirebaseField> Index(Func<(string Name, string? Parameter), string?> part)
    {
        Dictionary<string, FirebaseField> index = new(StringComparer.Ordinal);
        for (int i = 0; i < Documented.Length; i++)
        {
            if (part(Documented[i]) is { } name)
            {
                index.Add(Key(name), (FirebaseField)i);
            }
        }

        return index;
    }
}
