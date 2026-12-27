using Kyberware.Cli.Credentials;
using Kyberware.Cli.Rules;

namespace Kyberware.Cli.Stats;

/// <summary>
/// One dimension of a breakdown: its name on the command line, its name in the API, the words the
/// texts use for it, the column header, and whether the server keeps daily totals of clicks by it.
/// </summary>
/// <remarks>
/// The command line names follow the CLI's style (<c>os-family</c>; <c>template</c> for the API's
/// <c>campaign</c>) and accept the API names: <see cref="Parse"/> treats <c>_</c> and <c>-</c> alike and
/// takes <c>campaign</c> for <c>template</c>.
/// </remarks>
/// <param name="Name">The name on the command line, for example <c>os-family</c>.</param>
/// <param name="ApiName">The name the API takes, for example <c>os_family</c>.</param>
/// <param name="Singular">The singular in texts, for example <c>OS family</c>.</param>
/// <param name="Plural">The plural in texts, for example <c>OS families</c>.</param>
/// <param name="Header">The header of the label column, for example <c>OS family</c>.</param>
/// <param name="HasDailyTotals">
/// Whether the server keeps hourly and daily totals of clicks by this dimension (<c>country</c>,
/// <c>platform</c>, <c>channel</c>, <c>link</c>, <c>campaign</c>), so clicks older than its raw retention
/// can still be ranked by it.
/// </param>
internal sealed record StatsDimension(string Name, string ApiName, string Singular, string Plural, string Header, bool HasDailyTotals)
{
    /// <summary>The key the server reports for an empty value.</summary>
    private const string UnknownKey = "unknown";

    /// <summary>The channel: browser, in-app browsers of social apps, crawlers and the SDK.</summary>
    public static StatsDimension Channel { get; } = new("channel", "channel", "channel", "channels", "Channel", HasDailyTotals: true);

    /// <summary>The platform of a click: ios, android, desktop, other, bot or unknown.</summary>
    public static StatsDimension Platform { get; } = new("platform", "platform", "platform", "platforms", "Platform", HasDailyTotals: true);

    /// <summary>The link, by its id.</summary>
    public static StatsDimension Link { get; } = new("link", "link", "link", "links", "Link", HasDailyTotals: true);

    /// <summary>The template (the API's campaign), by its id.</summary>
    public static StatsDimension Template { get; } = new("template", "campaign", "template", "templates", "Template", HasDailyTotals: true);

    /// <summary>The A/B bucket of a click, a number from 0 to 99. The shares of a link's test divide these numbers among its variants.</summary>
    public static StatsDimension AbBucket { get; } = new("ab-bucket", "ab_bucket", "A/B bucket", "A/B buckets", "A/B bucket", HasDailyTotals: false);

    /// <summary>Every dimension, in the order the help names them.</summary>
    public static IReadOnlyList<StatsDimension> All { get; } =
    [
        new("country", "country", "country", "countries", "Country", HasDailyTotals: true),
        new("region", "region", "region", "regions", "Region", HasDailyTotals: false),
        Platform,
        new("os-family", "os_family", "OS family", "OS families", "OS family", HasDailyTotals: false),
        new("device-class", "device_class", "device class", "device classes", "Device class", HasDailyTotals: false),
        Channel,
        new("language", "language", "language", "languages", "Language", HasDailyTotals: false),
        new("referrer-host", "referrer_host", "referrer host", "referrer hosts", "Referrer host", HasDailyTotals: false),
        new("decision", "decision", "decision", "decisions", "Decision", HasDailyTotals: false),
        Link,
        Template,
        AbBucket,
    ];

    /// <summary>The command line names of every dimension, for completion and the texts.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. All.Select(dimension => dimension.Name)];

    /// <summary>
    /// The dimensions whose clicks recorded in consent mode <c>off</c> all fall into one <c>unknown</c> row: the
    /// visitor's country, region, platform, OS family, device class, language and referrer host.
    /// </summary>
    public bool DescribesVisitor => Name is "country" or "region" or "platform" or "os-family" or "device-class" or "language" or "referrer-host";

    /// <summary>
    /// Reads a dimension as typed: trimmed, ignoring case, <c>_</c> and <c>-</c> alike, <c>campaign</c> for
    /// <c>template</c>.
    /// </summary>
    /// <param name="text">The argument or the value of <c>--dimension</c>, or <see langword="null"/>.</param>
    /// <returns>The dimension.</returns>
    /// <exception cref="CliException">
    /// The text is blank (<c>Name the dimension, for example channel.</c>) or names no dimension
    /// (<c>"&lt;x&gt;" is not a dimension. Use one of: …</c>, a key-like value redacted); exit code
    /// <see cref="ExitCodes.Usage"/>.
    /// </exception>
    public static StatsDimension Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CliException("Name the dimension, for example channel.", ExitCodes.Usage);
        }

        string typed = text.Trim();
        string key = typed.Replace('_', '-');
        foreach (StatsDimension dimension in All)
        {
            if (string.Equals(key, dimension.Name, StringComparison.OrdinalIgnoreCase))
            {
                return dimension;
            }
        }

        if (string.Equals(key, Template.ApiName, StringComparison.OrdinalIgnoreCase))
        {
            return Template;
        }

        throw new CliException(
            "\"" + ApiKeyShape.RedactKeys(typed) + "\" is not a dimension. Use one of: " + string.Join(", ", Names) + ".",
            ExitCodes.Usage);
    }

    /// <summary>
    /// The label of a key that needs no lookup: the display name of a channel or a platform, <c>no A/B
    /// test</c> and <c>no template</c> for the <c>unknown</c> key of those dimensions, else the key itself.
    /// </summary>
    /// <param name="key">The key as the server sent it.</param>
    /// <returns>The label, not yet made safe for a terminal.</returns>
    public string StaticLabel(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (Equals(Channel))
        {
            return ClientVocabulary.ChannelDisplay(key) ?? key;
        }

        if (Equals(Platform))
        {
            return ClientVocabulary.PlatformDisplay(key) ?? key;
        }

        if (Equals(AbBucket) && string.Equals(key, UnknownKey, StringComparison.Ordinal))
        {
            return "no A/B test";
        }

        if (Equals(Template) && string.Equals(key, UnknownKey, StringComparison.Ordinal))
        {
            return "no template";
        }

        return key;
    }
}
