using System.CommandLine;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// The options and the <c>&lt;link&gt;</c> argument that several link commands share, each built new
/// per command with one name, help text and arity, so the same option reads the same everywhere.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>
/// Repeatable options are <see cref="Option{T}"/> of <see cref="string"/> arrays with one value per
/// token (<c>--tag a --tag b</c>); a value may hold a comma list, which
/// <c>LinkOptionParsers.SplitList</c> splits. When the option is not given the value is an empty array
/// or <see langword="null"/>; treat both alike.
/// </item>
/// <item>
/// Text options are <see cref="Option{T}"/> of nullable strings without a default, so <c>""</c> stays
/// distinct from an option that was not given.
/// </item>
/// <item>
/// A command may replace <see cref="Symbol.Description"/> of an option it gets here when its own
/// meaning needs other words.
/// </item>
/// </list>
/// </remarks>
internal static class LinkOptionFactory
{
    /// <summary>The description of every <c>&lt;link&gt;</c> argument.</summary>
    public const string LinkDescription = "The link: its slug (autumn), short URL (go.example.com/autumn) or id.";

    /// <summary>The description of <c>--domain</c> next to a <c>&lt;link&gt;</c> argument.</summary>
    public const string LinkDomainDescription = "The domain of the link, when its slug exists on several domains.";

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    /// <param name="optional">Whether the argument may be left out, as in <c>links test --list-presets</c>.</param>
    /// <returns>The argument; its value is <see langword="null"/> when it was left out.</returns>
    public static Argument<string?> LinkArgument(bool optional = false) =>
        new("link")
        {
            Description = LinkDescription,
            Arity = optional ? ArgumentArity.ZeroOrOne : ArgumentArity.ExactlyOne,
        };

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    /// <param name="description">The help text, for example <see cref="LinkDomainDescription"/>.</param>
    /// <returns>The option.</returns>
    public static Option<string?> Domain(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        return Text("--domain", "host|id", description);
    }

    /// <summary><c>--title &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Title() =>
        Text("--title", "text", "The title, shown in lists. With edit, \"\" removes it.");

    /// <summary><c>--description &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Description() =>
        Text("--description", "text", "An internal description. With edit, \"\" removes it.");

    /// <summary><c>--target-url &lt;url&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> TargetUrl() =>
        Text("--target-url", "url", "The web address the link sends visitors to when no app rule applies.");

    /// <summary><c>--deeplink-path &lt;path&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> DeeplinkPath() =>
        Text("--deeplink-path", "path", "The path handed to the app, for example /product/123. With edit, \"\" removes it.");

    /// <summary><c>--tag &lt;tag&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> Tag() =>
        Repeatable("--tag", "tag", "A tag. Repeat the option or separate tags with commas.");

    /// <summary><c>--tags &lt;list&gt;</c>: replaces every tag.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Tags() =>
        Text("--tags", "list", "Replace all tags with this comma-separated list; \"\" removes every tag. Excludes --add-tag and --remove-tag.");

    /// <summary><c>--add-tag &lt;tag&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> AddTag() =>
        Repeatable("--add-tag", "tag", "Add a tag. Repeat the option or separate tags with commas.");

    /// <summary><c>--remove-tag &lt;tag&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> RemoveTag() =>
        Repeatable("--remove-tag", "tag", "Remove a tag. Repeat the option or separate tags with commas.");

    /// <summary><c>--utm &lt;key=value&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> Utm() =>
        Repeatable("--utm", "key=value", "A UTM parameter, for example utm_source=newsletter. Repeat the option for more.");

    /// <summary><c>--utm-source &lt;value&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> UtmSource() =>
        Text("--utm-source", "value", "Same as --utm utm_source=<value>.");

    /// <summary><c>--utm-medium &lt;value&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> UtmMedium() =>
        Text("--utm-medium", "value", "Same as --utm utm_medium=<value>.");

    /// <summary><c>--utm-campaign &lt;value&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> UtmCampaign() =>
        Text("--utm-campaign", "value", "Same as --utm utm_campaign=<value>.");

    /// <summary><c>--remove-utm &lt;key&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> RemoveUtm() =>
        Repeatable("--remove-utm", "key", "Remove a UTM parameter by its key. Repeat the option or separate keys with commas.");

    /// <summary><c>--clear-utm</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<bool> ClearUtm() =>
        Flag("--clear-utm", "Remove every UTM parameter. --utm options given as well are applied after it.");

    /// <summary><c>--og-title &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgTitle() =>
        Text("--og-title", "text", "The Open Graph title of the link preview. With edit, \"\" removes it.");

    /// <summary><c>--og-description &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgDescription() =>
        Text("--og-description", "text", "The Open Graph description of the link preview. With edit, \"\" removes it.");

    /// <summary><c>--og-image &lt;url&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgImage() =>
        Text("--og-image", "url", "The absolute address of the Open Graph image. With edit, \"\" removes it.");

    /// <summary><c>--og-site-name &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgSiteName() =>
        Text("--og-site-name", "text", "The Open Graph site name. With edit, \"\" removes it.");

    /// <summary><c>--og-type &lt;type&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgType() =>
        Text("--og-type", "type", "The Open Graph type, for example website. With edit, \"\" removes it.");

    /// <summary><c>--og-twitter-card &lt;card&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> OgTwitterCard() =>
        Text("--og-twitter-card", "card", "The Twitter card type, for example summary_large_image. With edit, \"\" removes it.");

    /// <summary><c>--clear-og</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<bool> ClearOg() =>
        Flag("--clear-og", "Remove all Open Graph metadata. --og-* options given as well are applied after it.");

    /// <summary><c>--template &lt;name|id&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Template() =>
        Text("--template", "name|id", "The template (campaign) that prefills the link, by name or id.");

    /// <summary><c>--starts-at &lt;time&gt;</c>, read by <see cref="TimeArgument"/>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> StartsAt() =>
        Text("--starts-at", "time", "When the link starts to answer, in ISO 8601, for example 2026-12-24T18:00 (local time) or 2026-12-24T17:00:00Z. With edit, \"\" removes it.");

    /// <summary><c>--expires-at &lt;time&gt;</c>, read by <see cref="TimeArgument"/>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> ExpiresAt() =>
        Text("--expires-at", "time", "When the link stops answering, in ISO 8601, for example 2026-12-31T23:59 (local time) or 2026-12-31T22:59:00Z. With edit, \"\" removes it.");

    /// <summary><c>--expired-url &lt;url&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> ExpiredUrl() =>
        Text("--expired-url", "url", "Where the link sends visitors after it expired, instead of answering 404. With edit, \"\" removes it.");

    /// <summary><c>--app &lt;app&gt;</c>, repeatable.</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> App() =>
        Repeatable("--app", "app", "An app that opens the link: its bundle id (com.example.shop), ios:<bundle id>, android:<bundle id> or its id. Repeat the option for more.");

    /// <summary><c>--rules-file &lt;path|-&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> RulesFile() =>
        Text("--rules-file", "path|-", "A YAML or JSON file with the routing rules, as `kyberware links rules show <link> --output yaml` writes it; - reads standard input. " + LocalFiles.StandardStreamHelp);

    /// <summary><c>--note &lt;text&gt;</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Note() =>
        Text("--note", "text", "A note stored with this change in the link's version history.");

    /// <summary>A text option without a default.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Text(string name, string helpName, string description) =>
        new(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>A repeatable option: one value per token, at least one value when given.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string[]> Repeatable(string name, string helpName, string description) =>
        new(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };

    /// <summary>A flag.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<bool> Flag(string name, string description) =>
        new(name)
        {
            Description = description,
        };
}
