using System.CommandLine;

using Kyberware.Cli.Links;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// The options <c>domains add</c> and <c>domains edit</c> share: <c>--consent-mode</c> and the six
/// default Open Graph values (<c>--og-title</c> and the rest), read into <see cref="OgChanges"/>;
/// <c>edit</c> adds <c>--clear-og</c> and <c>inherit</c> for the consent mode.
/// </summary>
/// <remarks>
/// The server stores the default Open Graph values but never returns them, so <c>edit</c> cannot merge
/// them: it replaces all six, and the help of every <c>--og-*</c> option of <c>edit</c> says so.
/// </remarks>
internal sealed class DomainOptions
{
    /// <summary>The consent mode that counts clicks without data about the visitor.</summary>
    public const string Off = "off";

    /// <summary>The consent mode that stores general data of a click, but matches no install to it.</summary>
    public const string AggregateOnly = "aggregate_only";

    /// <summary>The consent mode that also matches installs to clicks, for visitors who consent.</summary>
    public const string Full = "full";

    /// <summary>The <c>edit</c> value that removes the override, so the domain follows the workspace again.</summary>
    public const string Inherit = "inherit";

    /// <summary>The help text of <c>--consent-mode</c>.</summary>
    public const string ConsentModeDescription =
        "Collect less on this domain than the workspace allows. A domain can only tighten the workspace's consent mode.";

    /// <summary>The help text of every <c>--og-*</c> option of <c>add</c>.</summary>
    public const string OgDescription = "Default Open Graph value for links on this domain that set none.";

    /// <summary>What the help of every <c>--og-*</c> option of <c>edit</c> adds.</summary>
    public const string OgReplaceNote = "Replaces all six default values; those you do not name become empty.";

    /// <summary>Whether the options belong to <c>edit</c>.</summary>
    private readonly bool _edit;

    /// <summary>Creates the options of one command.</summary>
    /// <param name="edit">
    /// <see langword="true"/> for <c>domains edit</c>: <c>--consent-mode</c> also takes <c>inherit</c>, the
    /// <c>--og-*</c> help names the replacement, and <c>--clear-og</c> is added.
    /// </param>
    public DomainOptions(bool edit)
    {
        _edit = edit;
        string og = edit ? OgDescription + " " + OgReplaceNote : OgDescription;

        ConsentMode = new Option<string?>("--consent-mode")
        {
            Description = edit
                ? ConsentModeDescription + " inherit (or \"\") removes the override, so the domain follows the workspace again."
                : ConsentModeDescription,
            HelpName = edit ? "off|aggregate_only|full|inherit" : "off|aggregate_only|full",
            Arity = ArgumentArity.ExactlyOne,
        };
        OgTitle = Text("--og-title", "text", og);
        OgDescriptionOption = Text("--og-description", "text", og);
        OgImage = Text("--og-image", "url", og);
        OgSiteName = Text("--og-site-name", "text", og);
        OgType = Text("--og-type", "type", og);
        OgTwitterCard = Text("--og-twitter-card", "card", og);
        ClearOg = edit
            ? new Option<bool>("--clear-og")
            {
                Description = "Remove all six default Open Graph values. --og-* options given as well are applied after it.",
            }
            : null;
    }

    /// <summary><c>--consent-mode &lt;mode&gt;</c>.</summary>
    public Option<string?> ConsentMode { get; }

    /// <summary><c>--og-title &lt;text&gt;</c>.</summary>
    public Option<string?> OgTitle { get; }

    /// <summary><c>--og-description &lt;text&gt;</c>.</summary>
    public Option<string?> OgDescriptionOption { get; }

    /// <summary><c>--og-image &lt;url&gt;</c>.</summary>
    public Option<string?> OgImage { get; }

    /// <summary><c>--og-site-name &lt;text&gt;</c>.</summary>
    public Option<string?> OgSiteName { get; }

    /// <summary><c>--og-type &lt;type&gt;</c>.</summary>
    public Option<string?> OgType { get; }

    /// <summary><c>--og-twitter-card &lt;card&gt;</c>.</summary>
    public Option<string?> OgTwitterCard { get; }

    /// <summary><c>--clear-og</c>, only on <c>edit</c>; <see langword="null"/> on <c>add</c>.</summary>
    public Option<bool>? ClearOg { get; }

    /// <summary>
    /// Adds the options to a command: <c>--consent-mode</c>, the six <c>--og-*</c> options, then
    /// <c>--clear-og</c> on <c>edit</c>.
    /// </summary>
    /// <param name="command">The command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(ConsentMode);
        command.Options.Add(OgTitle);
        command.Options.Add(OgDescriptionOption);
        command.Options.Add(OgImage);
        command.Options.Add(OgSiteName);
        command.Options.Add(OgType);
        command.Options.Add(OgTwitterCard);
        if (ClearOg is not null)
        {
            command.Options.Add(ClearOg);
        }
    }

    /// <summary>Reads the six <c>--og-*</c> options.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The options; a member is <see langword="null"/> when its option was not given.</returns>
    public OgChanges ReadOg(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);

        return new OgChanges(
            parse.GetValue(OgTitle),
            parse.GetValue(OgDescriptionOption),
            parse.GetValue(OgImage),
            parse.GetValue(OgSiteName),
            parse.GetValue(OgType),
            parse.GetValue(OgTwitterCard));
    }

    /// <summary>Reads <c>--clear-og</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns><see langword="true"/> when <c>--clear-og</c> was given (never on <c>add</c>).</returns>
    public bool ReadClearOg(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return ClearOg is not null && parse.GetValue(ClearOg);
    }

    /// <summary>Reads <c>--consent-mode</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>
    /// <see langword="null"/> when the option was not given; else <c>off</c>, <c>aggregate_only</c> or
    /// <c>full</c>, or on <c>edit</c> <c>""</c> for <c>inherit</c> and <c>""</c>, which removes the override.
    /// </returns>
    /// <exception cref="CliException">The value is not one of the modes (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public string? ReadConsentMode(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return ParseConsentMode(parse.GetValue(ConsentMode), _edit);
    }

    /// <summary>Reads a <c>--consent-mode</c> value: trimmed, either case.</summary>
    /// <param name="text">The value as typed, or <see langword="null"/> when the option was not given.</param>
    /// <param name="allowInherit">Whether <c>inherit</c> and <c>""</c> are accepted (<c>edit</c>).</param>
    /// <returns>
    /// <see langword="null"/> for <see langword="null"/>; the mode in lower case; <c>""</c> for
    /// <c>inherit</c> and <c>""</c> when <paramref name="allowInherit"/> is set.
    /// </returns>
    /// <exception cref="CliException">
    /// Any other value: <c>--consent-mode must be off, aggregate_only or full.</c> (with <c>, full or
    /// inherit</c> on <c>edit</c>), exit code <see cref="ExitCodes.Usage"/>.
    /// </exception>
    internal static string? ParseConsentMode(string? text, bool allowInherit)
    {
        if (text is null)
        {
            return null;
        }

        string mode = text.Trim().ToLowerInvariant();
        if (mode is Off or AggregateOnly or Full)
        {
            return mode;
        }

        if (allowInherit && mode is Inherit or "")
        {
            return string.Empty;
        }

        throw new CliException(
            allowInherit
                ? "--consent-mode must be off, aggregate_only, full or inherit."
                : "--consent-mode must be off, aggregate_only or full.",
            ExitCodes.Usage);
    }

    /// <summary>A text option without a default, so <c>""</c> stays distinct from an option that was not given.</summary>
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
}
