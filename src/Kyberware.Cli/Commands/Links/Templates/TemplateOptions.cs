using System.CommandLine;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// The options <c>links templates create</c> and <c>edit</c> share (§1.18): <c>--name</c>,
/// <c>--target-url</c>, <c>--deeplink-path</c>, <c>--utm</c> and its shortcuts, the <c>--og-*</c>
/// options and <c>--rules-file</c>, built new for each command with the texts of a template.
/// </summary>
/// <remarks>
/// The tag options differ between the two commands, so each command adds its own; the commands
/// also choose the help order.
/// </remarks>
internal sealed class TemplateOptions
{
    /// <summary>Whether the options belong to <c>edit</c>, which also has <c>--remove-utm</c>.</summary>
    private readonly bool _edit;

    /// <summary>Creates the options of one command.</summary>
    /// <param name="edit"><see langword="true"/> for <c>edit</c>, where every option is optional and <c>""</c> removes a value.</param>
    public TemplateOptions(bool edit)
    {
        _edit = edit;
        Name = new Option<string?>("--name")
        {
            Description = edit
                ? "The new name of the template, 1 to 200 characters."
                : "The name of the template, 1 to 200 characters. Links name it with --template <name>.",
            HelpName = "name",
            Arity = ArgumentArity.ExactlyOne,
            Required = !edit,
        };

        TargetUrl = LinkOptionFactory.TargetUrl();
        TargetUrl.Description = "The target URL of links created from the template when they name none.";

        DeeplinkPath = LinkOptionFactory.DeeplinkPath();
        DeeplinkPath.Description = "The deep link path of links created from the template when they name none, for example /product/123.";

        Utm = LinkOptionFactory.Utm();
        UtmSource = LinkOptionFactory.UtmSource();
        UtmMedium = LinkOptionFactory.UtmMedium();
        UtmCampaign = LinkOptionFactory.UtmCampaign();
        OgTitle = LinkOptionFactory.OgTitle();
        OgDescription = LinkOptionFactory.OgDescription();
        OgImage = LinkOptionFactory.OgImage();
        OgSiteName = LinkOptionFactory.OgSiteName();
        OgType = LinkOptionFactory.OgType();
        OgTwitterCard = LinkOptionFactory.OgTwitterCard();

        if (edit)
        {
            foreach (Option option in (Option[])
                [TargetUrl, DeeplinkPath, OgTitle, OgDescription, OgImage, OgSiteName, OgType, OgTwitterCard])
            {
                option.Description += LinkOptionFactory.RemoveNote;
            }
        }

        RulesFile = LinkOptionFactory.RulesFile();
        RulesFile.Description = "A YAML or JSON file with the routing rules of links created from the template that bring "
            + "none of their own, as `kyberware links rules show <link> --output yaml` writes it; an empty list means no rules"
            + (edit ? " and removes them" : string.Empty)
            + "; - reads standard input. " + LocalFiles.StandardStreamHelp;
    }

    /// <summary><c>--name &lt;name&gt;</c>; required for <c>create</c>.</summary>
    public Option<string?> Name { get; }

    /// <summary><c>--target-url &lt;url&gt;</c>.</summary>
    public Option<string?> TargetUrl { get; }

    /// <summary><c>--deeplink-path &lt;path&gt;</c>.</summary>
    public Option<string?> DeeplinkPath { get; }

    /// <summary><c>--utm &lt;key=value&gt;</c>, repeatable.</summary>
    public Option<string[]> Utm { get; }

    /// <summary><c>--utm-source &lt;value&gt;</c>.</summary>
    public Option<string?> UtmSource { get; }

    /// <summary><c>--utm-medium &lt;value&gt;</c>.</summary>
    public Option<string?> UtmMedium { get; }

    /// <summary><c>--utm-campaign &lt;value&gt;</c>.</summary>
    public Option<string?> UtmCampaign { get; }

    /// <summary><c>--og-title &lt;text&gt;</c>.</summary>
    public Option<string?> OgTitle { get; }

    /// <summary><c>--og-description &lt;text&gt;</c>.</summary>
    public Option<string?> OgDescription { get; }

    /// <summary><c>--og-image &lt;url&gt;</c>.</summary>
    public Option<string?> OgImage { get; }

    /// <summary><c>--og-site-name &lt;text&gt;</c>.</summary>
    public Option<string?> OgSiteName { get; }

    /// <summary><c>--og-type &lt;type&gt;</c>.</summary>
    public Option<string?> OgType { get; }

    /// <summary><c>--og-twitter-card &lt;card&gt;</c>.</summary>
    public Option<string?> OgTwitterCard { get; }

    /// <summary><c>--rules-file &lt;path|-&gt;</c>.</summary>
    public Option<string?> RulesFile { get; }

    /// <summary>Adds the UTM options to a command, in help order.</summary>
    /// <param name="command">The command.</param>
    public void AddUtmTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(Utm);
        command.Options.Add(UtmSource);
        command.Options.Add(UtmMedium);
        command.Options.Add(UtmCampaign);
    }

    /// <summary>Adds the Open Graph options to a command, in help order.</summary>
    /// <param name="command">The command.</param>
    public void AddOgTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Options.Add(OgTitle);
        command.Options.Add(OgDescription);
        command.Options.Add(OgImage);
        command.Options.Add(OgSiteName);
        command.Options.Add(OgType);
        command.Options.Add(OgTwitterCard);
    }

    /// <summary>Reads <c>--name</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The trimmed name, or <see langword="null"/> when the option was not given.</returns>
    /// <exception cref="CliException">The name is empty or too long (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public string? ReadName(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return parse.GetValue(Name) is { } name ? TemplateRequestBuilder.ReadName(name) : null;
    }

    /// <summary>Reads <c>--utm</c>, <c>--utm-source</c>, <c>--utm-medium</c> and <c>--utm-campaign</c>.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The UTM keys to set.</returns>
    /// <exception cref="CliException">A value is malformed or a key is set twice (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public Dictionary<string, string> ReadUtm(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return LinkOptionParsers.ParseUtm(
            parse.GetValue(Utm),
            parse.GetValue(UtmSource),
            parse.GetValue(UtmMedium),
            parse.GetValue(UtmCampaign),
            canRemove: _edit);
    }

    /// <summary>Reads the <c>--og-*</c> options.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The options; a member is <see langword="null"/> when its option was not given.</returns>
    public OgChanges ReadOg(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        return new OgChanges(
            parse.GetValue(OgTitle),
            parse.GetValue(OgDescription),
            parse.GetValue(OgImage),
            parse.GetValue(OgSiteName),
            parse.GetValue(OgType),
            parse.GetValue(OgTwitterCard));
    }
}
