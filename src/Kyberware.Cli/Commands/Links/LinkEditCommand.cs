using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links edit &lt;link&gt;</c>: changes the members the options name and nothing else
/// (<c>PATCH /api/v1/links/{id}</c>).
/// </summary>
/// <remarks>
/// <para>
/// Tags, UTM parameters, Open Graph metadata and <c>--app</c> rules are merged into the link's current
/// values in the order clear, remove, set; the server replaces these members whole, so the merged
/// value is sent. A write conflict is tried once more from the link read again.
/// </para>
/// <para>
/// The server adds a version for every write, even one that changes nothing, so a request whose
/// members all equal the link's is not sent. With <c>--target-url</c> and <c>--app</c> together the
/// rules are sent, so the server does not move the default rule to the new target itself; the CLI
/// does, as the server would.
/// </para>
/// <para>
/// An empty value removes what the option names. For a text the request has the empty text. A time and the id of a
/// template cannot be empty, so the request has <c>null</c> for them.
/// </para>
/// </remarks>
internal sealed class LinkEditCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Change a link. Only the options you give change.";

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary><c>--title &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _title = LinkOptionFactory.Title();

    /// <summary><c>--description &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _description = LinkOptionFactory.Description();

    /// <summary><c>--target-url &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _targetUrl = LinkOptionFactory.TargetUrl();

    /// <summary><c>--deeplink-path &lt;path&gt;</c>.</summary>
    private readonly Option<string?> _deeplinkPath = LinkOptionFactory.DeeplinkPath();

    /// <summary><c>--tags &lt;list&gt;</c>.</summary>
    private readonly Option<string?> _tags = LinkOptionFactory.Tags();

    /// <summary><c>--add-tag &lt;tag&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _addTag = LinkOptionFactory.AddTag();

    /// <summary><c>--remove-tag &lt;tag&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _removeTag = LinkOptionFactory.RemoveTag();

    /// <summary><c>--utm &lt;key=value&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _utm = LinkOptionFactory.Utm();

    /// <summary><c>--utm-source &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmSource = LinkOptionFactory.UtmSource();

    /// <summary><c>--utm-medium &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmMedium = LinkOptionFactory.UtmMedium();

    /// <summary><c>--utm-campaign &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmCampaign = LinkOptionFactory.UtmCampaign();

    /// <summary><c>--remove-utm &lt;key&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _removeUtm = LinkOptionFactory.RemoveUtm();

    /// <summary><c>--clear-utm</c>.</summary>
    private readonly Option<bool> _clearUtm = LinkOptionFactory.ClearUtm();

    /// <summary><c>--og-title &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _ogTitle = LinkOptionFactory.OgTitle();

    /// <summary><c>--og-description &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _ogDescription = LinkOptionFactory.OgDescription();

    /// <summary><c>--og-image &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _ogImage = LinkOptionFactory.OgImage();

    /// <summary><c>--og-site-name &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _ogSiteName = LinkOptionFactory.OgSiteName();

    /// <summary><c>--og-type &lt;type&gt;</c>.</summary>
    private readonly Option<string?> _ogType = LinkOptionFactory.OgType();

    /// <summary><c>--og-twitter-card &lt;card&gt;</c>.</summary>
    private readonly Option<string?> _ogTwitterCard = LinkOptionFactory.OgTwitterCard();

    /// <summary><c>--clear-og</c>.</summary>
    private readonly Option<bool> _clearOg = LinkOptionFactory.ClearOg();

    /// <summary><c>--template &lt;name|id&gt;</c>.</summary>
    private readonly Option<string?> _template = LinkOptionFactory.Template();

    /// <summary><c>--starts-at &lt;time&gt;</c>.</summary>
    private readonly Option<string?> _startsAt = LinkOptionFactory.StartsAt();

    /// <summary><c>--expires-at &lt;time&gt;</c>.</summary>
    private readonly Option<string?> _expiresAt = LinkOptionFactory.ExpiresAt();

    /// <summary><c>--expired-url &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _expiredUrl = LinkOptionFactory.ExpiredUrl();

    /// <summary><c>--activate</c>.</summary>
    private readonly Option<bool> _activate = new("--activate")
    {
        Description = "Switch the link on, for example after archive. Excludes --deactivate.",
    };

    /// <summary><c>--deactivate</c>.</summary>
    private readonly Option<bool> _deactivate = new("--deactivate")
    {
        Description = "Switch the link off, as archive does. Excludes --activate.",
    };

    /// <summary><c>--app &lt;app&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _app = LinkOptionFactory.App();

    /// <summary><c>--note &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _note = LinkOptionFactory.Note();

    /// <summary>Creates the options; the shared ones get the wording of this command.</summary>
    private LinkEditCommand()
    {
        _template.Description = "Record this template (campaign) on the link, by name or id. Its values are not applied to the link. "
            + "\"\" removes the template from the link.";
        _app.Description = "An app that opens the link: its bundle id (com.example.shop), ios:<bundle id>, android:<bundle id> or its id. "
            + "Its rule replaces the rule of the same app or goes on top. Repeat the option for more.";

        foreach (Option option in (Option[])
        [
            _title, _description, _deeplinkPath, _ogTitle, _ogDescription, _ogImage, _ogSiteName, _ogType, _ogTwitterCard,
            _startsAt, _expiresAt, _expiredUrl,
        ])
        {
            option.Description += LinkOptionFactory.RemoveNote;
        }
    }

    /// <summary>Builds <c>kyberware links edit</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkEditCommand edit = new();
        Command command = new("edit", Description);
        command.Arguments.Add(edit._link);
        Option[] options =
        [
            edit._domain, edit._title, edit._description, edit._targetUrl, edit._deeplinkPath, edit._tags, edit._addTag,
            edit._removeTag, edit._utm, edit._utmSource, edit._utmMedium, edit._utmCampaign, edit._removeUtm, edit._clearUtm,
            edit._ogTitle, edit._ogDescription, edit._ogImage, edit._ogSiteName, edit._ogType, edit._ogTwitterCard,
            edit._clearOg, edit._template, edit._startsAt, edit._expiresAt, edit._expiredUrl, edit._activate,
            edit._deactivate, edit._app, edit._note,
        ];
        foreach (Option option in options)
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => edit.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Changes the link.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string reference = parse.GetValue(_link) ?? string.Empty;
        string? title = parse.GetValue(_title);
        string? description = parse.GetValue(_description);
        string? targetUrl = parse.GetValue(_targetUrl);
        string? deeplinkPath = parse.GetValue(_deeplinkPath);
        string? expiredUrl = parse.GetValue(_expiredUrl);
        string? templateText = parse.GetValue(_template);
        string? tagsText = parse.GetValue(_tags);
        string[]? addTagValues = parse.GetValue(_addTag);
        string[]? removeTagValues = parse.GetValue(_removeTag);
        bool clearUtm = parse.GetValue(_clearUtm);
        bool clearOg = parse.GetValue(_clearOg);
        bool activate = parse.GetValue(_activate);
        bool deactivate = parse.GetValue(_deactivate);
        IReadOnlyList<string> appValues = LinkOptionParsers.SplitList(parse.GetValue(_app));
        string? note = parse.GetValue(_note);

        // Checks that need no request.
        if (targetUrl is not null && string.IsNullOrWhiteSpace(targetUrl))
        {
            throw new CliException("The target URL cannot be cleared.", ExitCodes.Usage);
        }

        Change<DateTimeOffset?> startsAt = ParseTime(parse.GetValue(_startsAt), context.LocalTimeZone);
        Change<DateTimeOffset?> expiresAt = ParseTime(parse.GetValue(_expiresAt), context.LocalTimeZone);
        if (tagsText is not null && addTagValues is { Length: > 0 })
        {
            throw new CliException("Use either --tags or --add-tag, not both.", ExitCodes.Usage);
        }

        if (tagsText is not null && removeTagValues is { Length: > 0 })
        {
            throw new CliException("Use either --tags or --remove-tag, not both.", ExitCodes.Usage);
        }

        if (activate && deactivate)
        {
            throw new CliException("Use either --activate or --deactivate, not both.", ExitCodes.Usage);
        }

        Dictionary<string, string> utmSet = LinkOptionParsers.ParseUtm(
            parse.GetValue(_utm),
            parse.GetValue(_utmSource),
            parse.GetValue(_utmMedium),
            parse.GetValue(_utmCampaign),
            canRemove: true);
        IReadOnlyList<string> removeUtm = LinkOptionParsers.SplitList(parse.GetValue(_removeUtm));
        IReadOnlyList<string> addTags = LinkOptionParsers.SplitList(addTagValues);
        IReadOnlyList<string> removeTags = LinkOptionParsers.SplitList(removeTagValues);
        IReadOnlyList<string>? replaceTags = tagsText is null ? null : LinkOptionParsers.SplitList([tagsText]);
        OgChanges og = new(
            parse.GetValue(_ogTitle),
            parse.GetValue(_ogDescription),
            parse.GetValue(_ogImage),
            parse.GetValue(_ogSiteName),
            parse.GetValue(_ogType),
            parse.GetValue(_ogTwitterCard));

        bool tagsGiven = replaceTags is not null || addTags.Count > 0 || removeTags.Count > 0;
        bool utmGiven = utmSet.Count > 0 || removeUtm.Count > 0 || clearUtm;
        bool ogGiven = og.Any || clearOg;
        bool appsGiven = appValues.Count > 0;
        bool anyChange = title is not null || description is not null || targetUrl is not null || deeplinkPath is not null
            || expiredUrl is not null || startsAt.IsGiven || expiresAt.IsGiven || templateText is not null
            || tagsGiven || utmGiven || ogGiven || activate || deactivate || appsGiven;
        if (!anyChange)
        {
            throw new CliException("Nothing to change. Name at least one option, for example --title.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ResolvedLink resolved = await new LinkResolver(api, new DomainResolver(api)).ResolveAsync(
            reference,
            parse.GetValue(_domain),
            cancellationToken);
        LinkResponse current = resolved.Link;
        LinkGuards.EnsureWritable(current);

        Change<Guid?> campaignId = templateText is null ? default
            : string.IsNullOrWhiteSpace(templateText) ? Change.To<Guid?>(null)
            : Change.To<Guid?>((await new TemplateResolver(api).ResolveAsync(templateText, cancellationToken)).Id);
        IReadOnlyList<RoutingRule>? appRules = null;
        if (appsGiven)
        {
            AppResolver resolver = new(api);
            List<AppResponse> apps = [];
            foreach (string value in appValues)
            {
                apps.AddRange(await resolver.ResolveAsync(value, cancellationToken));
            }

            appRules = AppRules.BuildAll(apps);
        }

        // The body, built from a link: the resolved one, and the one read again after a write conflict.
        UpdateLinkRequest Build(LinkResponse link)
        {
            IReadOnlyList<RoutingRule>? rules = null;
            if (appRules is not null)
            {
                rules = AppRules.Merge(link.RoutingRules, appRules);
                if (targetUrl is not null && link.TargetUrl is { } previousTarget)
                {
                    rules = AppRules.Retarget(rules, previousTarget, targetUrl.Trim());
                }
            }

            return new UpdateLinkRequest
            {
                Title = Change.IfNotNull(title),
                Description = Change.IfNotNull(description),
                TargetUrl = targetUrl is null ? default : Change.To(targetUrl),
                DeeplinkPath = Change.IfNotNull(deeplinkPath),
                RoutingRules = Change.IfNotNull(rules),
                Og = Change.IfNotNull(ogGiven ? LinkOptionParsers.ApplyOg(link.Og, og, clearOg) : null),
                Utm = Change.IfNotNull(utmGiven ? LinkOptionParsers.ApplyUtm(link.Utm, utmSet, removeUtm, clearUtm) : null),
                CampaignId = campaignId,
                Tags = Change.IfNotNull(tagsGiven ? LinkOptionParsers.ApplyTags(link.Tags, replaceTags, addTags, removeTags) : null),
                StartsAt = startsAt,
                ExpiresAt = expiresAt,
                ExpiredUrl = Change.IfNotNull(expiredUrl),
                IsActive = activate ? Change.To(true) : deactivate ? Change.To(false) : default,
                ChangeNote = string.IsNullOrWhiteSpace(note) ? null : note,
            };
        }

        if (LinkChangeComparer.Changes(Build(current), current).Count == 0)
        {
            context.Output.Info("Link " + LinkDisplay.ShortLink(current) + " already has these values, so nothing was saved.");
            LinkColumns.WriteDocument(context.Output, current, context.Now);
            return ExitCodes.Success;
        }

        // A value computed from the link is checked against a version jump: someone else wrote meanwhile.
        bool readModifyWrite = addTags.Count > 0 || removeTags.Count > 0 || utmGiven || og.Any || appsGiven;
        LinkUpdate update = await LinkUpdater.PatchAsync(
            context,
            api,
            current,
            Build,
            readModifyWrite,
            retryOnConflict: true,
            LinkDisplay.HintReference(resolved),
            cancellationToken);
        LinkResponse after = update.After;

        if (context.Output.Format != OutputFormat.Table)
        {
            LinkColumns.WriteDocument(context.Output, after, context.Now);
            return ExitCodes.Success;
        }

        context.Output.Success(
            "Link " + LinkDisplay.ShortLink(after) + " updated, now version " + after.Version.ToString(CultureInfo.InvariantCulture) + ".");
        IReadOnlyList<string> changes = LinkChangeComparer.Changes(update.Before, after);
        if (changes.Count > 0)
        {
            context.Output.Info("Changed: " + string.Join(", ", changes) + ".");
        }

        if (campaignId.Value is not null)
        {
            context.Output.Info("The template's values are not applied to an existing link; only its id is recorded.");
        }

        if (changes.Contains(LinkChangeComparer.RoutingRules, StringComparer.Ordinal))
        {
            context.Output.WriteSectionLines(LinkDetailRows.RoutingHeading, LinkDetailRows.Routing(after.RoutingRules));
        }

        return ExitCodes.Success;
    }

    /// <summary>Reads <c>--starts-at</c> or <c>--expires-at</c>.</summary>
    /// <param name="text">The value, or <see langword="null"/> when not given.</param>
    /// <param name="zone">The zone of a time without an offset.</param>
    /// <returns>The instant, or <see langword="null"/> to remove it when the value is empty. Absent when not given.</returns>
    /// <exception cref="CliException">The value is not a time (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static Change<DateTimeOffset?> ParseTime(string? text, TimeZoneInfo zone) =>
        text is null ? default
        : string.IsNullOrWhiteSpace(text) ? Change.To<DateTimeOffset?>(null)
        : Change.To<DateTimeOffset?>(TimeArgument.Parse(text, zone));
}
