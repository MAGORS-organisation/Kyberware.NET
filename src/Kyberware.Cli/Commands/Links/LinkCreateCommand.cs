using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links create [&lt;target-url&gt;]</c>: creates a short link on the default domain or
/// the one <c>--domain</c> names, with routing rules from <c>--rules-file</c>, from <c>--app</c>, from
/// the template, or the server's one web rule to the target URL.
/// </summary>
/// <remarks>
/// <para>
/// Every link the CLI creates keeps a target URL (given, or the template's), so that a later
/// <c>--target-url</c> change also moves the default rule. <c>--app</c> builds one rule per app that
/// opens it or sends the visitor to its store, followed by the default web rule to the target URL.
/// </para>
/// <para>
/// The request carries a fresh idempotency key, so a retry after a lost answer returns the link the
/// first attempt created; the link is read from the answer's body, which a replay also carries.
/// </para>
/// </remarks>
internal sealed class LinkCreateCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Create a short link.";

    /// <summary>The <c>&lt;target-url&gt;</c> argument.</summary>
    private readonly Argument<string?> _target = new("target-url")
    {
        Description = "The web address the link sends visitors to. May be left out with --template when the template has one.",
        Arity = ArgumentArity.ZeroOrOne,
    };

    /// <summary><c>--slug &lt;slug&gt;</c>.</summary>
    private readonly Option<string?> _slug = new("--slug")
    {
        Description = "The slug, the part after the domain: 3 to 64 characters of a-z, 0-9, - and _. Default: 8 generated characters.",
        HelpName = "slug",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(
        "The domain of the new link, by host or id. Default: the default domain of the workspace.");

    /// <summary><c>--title &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _title = LinkOptionFactory.Title();

    /// <summary><c>--description &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _description = LinkOptionFactory.Description();

    /// <summary><c>--deeplink-path &lt;path&gt;</c>.</summary>
    private readonly Option<string?> _deeplinkPath = LinkOptionFactory.DeeplinkPath();

    /// <summary><c>--tag &lt;tag&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _tag = LinkOptionFactory.Tag();

    /// <summary><c>--utm &lt;key=value&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _utm = LinkOptionFactory.Utm();

    /// <summary><c>--utm-source &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmSource = LinkOptionFactory.UtmSource();

    /// <summary><c>--utm-medium &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmMedium = LinkOptionFactory.UtmMedium();

    /// <summary><c>--utm-campaign &lt;value&gt;</c>.</summary>
    private readonly Option<string?> _utmCampaign = LinkOptionFactory.UtmCampaign();

    /// <summary><c>--template &lt;name|id&gt;</c>.</summary>
    private readonly Option<string?> _template = LinkOptionFactory.Template();

    /// <summary><c>--starts-at &lt;time&gt;</c>.</summary>
    private readonly Option<string?> _startsAt = LinkOptionFactory.StartsAt();

    /// <summary><c>--expires-at &lt;time&gt;</c>.</summary>
    private readonly Option<string?> _expiresAt = LinkOptionFactory.ExpiresAt();

    /// <summary><c>--expired-url &lt;url&gt;</c>.</summary>
    private readonly Option<string?> _expiredUrl = LinkOptionFactory.ExpiredUrl();

    /// <summary><c>--inactive</c>.</summary>
    private readonly Option<bool> _inactive = new("--inactive")
    {
        Description = "Create the link switched off. Switch it on later with `kyberware links edit <link> --activate`.",
    };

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

    /// <summary><c>--app &lt;app&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _app = LinkOptionFactory.App();

    /// <summary><c>--rules-file &lt;path|-&gt;</c>.</summary>
    private readonly Option<string?> _rulesFile = LinkOptionFactory.RulesFile();

    /// <summary>Builds <c>kyberware links create</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkCreateCommand create = new();
        Command command = new("create", Description);
        command.Arguments.Add(create._target);
        Option[] options =
        [
            create._slug, create._domain, create._title, create._description, create._deeplinkPath, create._tag,
            create._utm, create._utmSource, create._utmMedium, create._utmCampaign, create._template, create._startsAt,
            create._expiresAt, create._expiredUrl, create._inactive, create._ogTitle, create._ogDescription, create._ogImage,
            create._ogSiteName, create._ogType, create._ogTwitterCard, create._app, create._rulesFile,
        ];
        foreach (Option option in options)
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => create.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Creates the link.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string? target = NullIfBlank(parse.GetValue(_target));
        string? templateText = parse.GetValue(_template);
        string? rulesFile = parse.GetValue(_rulesFile);
        IReadOnlyList<string> appValues = LinkOptionParsers.SplitList(parse.GetValue(_app));

        if (target is null && templateText is null)
        {
            throw new CliException(
                "Give the target URL, for example `kyberware links create https://example.com/page`.",
                ExitCodes.Usage,
                rulesFile is null
                    ? null
                    : "The CLI keeps a target URL on every link it creates, so that a later --target-url change also moves the default rule.");
        }

        if (appValues.Count > 0 && rulesFile is not null)
        {
            throw new CliException("Use either --app or --rules-file, not both.", ExitCodes.Usage);
        }

        Dictionary<string, string> utm = LinkOptionParsers.ParseUtm(
            parse.GetValue(_utm),
            parse.GetValue(_utmSource),
            parse.GetValue(_utmMedium),
            parse.GetValue(_utmCampaign),
            canRemove: false);
        DateTimeOffset? startsAt = ParseTime(parse.GetValue(_startsAt), context.LocalTimeZone);
        DateTimeOffset? expiresAt = ParseTime(parse.GetValue(_expiresAt), context.LocalTimeZone);
        OgChanges og = new(
            parse.GetValue(_ogTitle),
            parse.GetValue(_ogDescription),
            parse.GetValue(_ogImage),
            parse.GetValue(_ogSiteName),
            parse.GetValue(_ogType),
            parse.GetValue(_ogTwitterCard));

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver domains = new(api);

        // 1. The domain: an id is used as it is, a host is looked up, and without --domain the default.
        string? domainText = NullIfBlank(parse.GetValue(_domain));
        (Guid domainId, DomainResponse? domain) = await ChooseDomainAsync(domains, domainText, cancellationToken);
        string? switchedOff = SwitchedOffWarning(domain);
        if (switchedOff is not null)
        {
            context.Output.Warning(switchedOff);
        }

        // 2. The template.
        LinkTemplateResponse? template = templateText is null
            ? null
            : await new TemplateResolver(api).ResolveAsync(templateText, cancellationToken);

        // 3. The rules: from the file, from the apps, or none (the template's, else the server's web rule).
        IReadOnlyList<RoutingRule> rules = [];
        List<AppResponse> apps = [];
        if (rulesFile is not null)
        {
            string text = await LocalFiles.ReadTextAsync(rulesFile, context.OpenStandardInput, RulesYaml.MaxDocumentBytes, cancellationToken);
            string displayName = string.Equals(rulesFile, LocalFiles.StandardStream, StringComparison.Ordinal) ? "standard input" : rulesFile;
            RulesFileResult result = RulesFile.ParseOrThrow(text, displayName);
            foreach (RuleProblem advice in result.Advice)
            {
                context.Output.Warning(RuleProblemFormatter.Format(advice, result.Rules));
            }

            rules = result.Rules;
        }
        else if (appValues.Count > 0)
        {
            string appTarget = target ?? NullIfBlank(template?.TargetUrl) ?? throw new CliException(
                "--app needs a target URL, because the last rule sends every other client there.",
                ExitCodes.Usage);

            AppResolver resolver = new(api);
            foreach (string value in appValues)
            {
                apps.AddRange(await resolver.ResolveAsync(value, cancellationToken));
            }

            rules = AppRules.WithDefaultRule(AppRules.BuildAll(apps), appTarget);

            if (template is { RoutingRules.Count: > 0 })
            {
                context.Output.Warning("The rules of template \"" + template.Name + "\" are not used, because --app sets the link's rules.");
            }
        }

        // 4. The request, with a fresh key.
        CreateLinkRequest request = new()
        {
            DomainId = domainId,
            Slug = NullIfBlank(parse.GetValue(_slug)),
            Title = NullIfBlank(parse.GetValue(_title)),
            Description = NullIfBlank(parse.GetValue(_description)),
            TargetUrl = target ?? string.Empty,
            DeeplinkPath = NullIfBlank(parse.GetValue(_deeplinkPath)),
            RoutingRules = rules,
            Og = og.Any ? LinkOptionParsers.ApplyOg(null, og, clear: false) : null,
            Utm = utm,
            CampaignId = template?.Id,
            Tags = LinkOptionParsers.SplitList(parse.GetValue(_tag)),
            StartsAt = startsAt,
            ExpiresAt = expiresAt,
            ExpiredUrl = NullIfBlank(parse.GetValue(_expiredUrl)),
            IsActive = !parse.GetValue(_inactive),
        };
        LinkResponse created = await api.SendAsync<CreateLinkRequest, LinkResponse>(
            HttpMethod.Post,
            LinkApi.Links,
            request,
            IdempotencyKeys.New(),
            cancellationToken);

        foreach (AppResponse app in apps.DistinctBy(candidate => candidate.Id))
        {
            if (!app.DomainIds.Contains(created.DomainId))
            {
                context.Output.Warning(
                    "App " + TerminalText.Reveal(app.BundleId) + " (" + app.Platform + ") is not paired with " + created.Host
                        + ", so that domain does not open it. Pair them with `kyberware apps edit " + AppDisplay.Reference(app, null)
                        + " --add-domain " + created.Host + "`.");
            }
        }

        if (context.Output.Format != OutputFormat.Table)
        {
            LinkColumns.WriteDocument(context.Output, created, context.Now);
            return ExitCodes.Success;
        }

        context.Output.Success("Link created: " + LinkDisplay.ShortLink(created));
        context.Output.WriteSectionLines(LinkDetailRows.RoutingHeading, RuleDescriber.Describe(created.RoutingRules));
        int domainCount = domainText is null ? (await domains.ListAsync(cancellationToken)).Count : 0;
        string reference = LinkDisplay.HintReference(created, domainText is not null, domainCount);
        string file = (LocalFiles.IsWindowsDeviceName(created.Slug) ? "qr-" : string.Empty) + created.Slug + ".png";
        context.Output.Info("Next: kyberware links test " + reference + " · kyberware links qr " + reference + " -o " + file);
        return ExitCodes.Success;
    }

    /// <summary>
    /// The domain of the new link: <c>--domain &lt;id&gt;</c> as it is, without a request (an unknown id
    /// is the server's 404); <c>--domain &lt;host&gt;</c> looked up; without <c>--domain</c> the default domain.
    /// </summary>
    /// <param name="domains">The domain resolver.</param>
    /// <param name="domainText">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain id, and the domain when it was looked up.</returns>
    private static async Task<(Guid Id, DomainResponse? Domain)> ChooseDomainAsync(
        DomainResolver domains,
        string? domainText,
        CancellationToken cancellationToken)
    {
        if (domainText is null)
        {
            DomainResponse chosen = await domains.DefaultAsync(cancellationToken);
            return (chosen.Id, chosen);
        }

        if (Guid.TryParse(domainText, out Guid id))
        {
            return (id, null);
        }

        DomainResponse domain = await domains.ResolveAsync(domainText, cancellationToken);
        return (domain.Id, domain);
    }

    /// <summary>
    /// The warning for a link on a domain that is switched off: one that waits for its DNS TXT record
    /// (<c>DomainState.IsWaitingForDns</c>) answers once <c>kyberware domains verify</c> succeeds, any
    /// other once the domain is switched on.
    /// </summary>
    /// <param name="domain">The domain of the link, or <see langword="null"/> when it was not looked up.</param>
    /// <returns>The warning, or <see langword="null"/> for an active or unknown domain.</returns>
    private static string? SwitchedOffWarning(DomainResponse? domain)
    {
        if (domain is not { IsActive: false })
        {
            return null;
        }

        return DomainState.IsWaitingForDns(domain)
            ? "The domain " + domain.Host + " is waiting for its DNS TXT record, so the link will not answer until"
                + " `kyberware domains verify " + domain.Host + "` succeeds."
            : "The domain " + domain.Host + " is switched off, so the link will not answer until the domain is switched on.";
    }

    /// <summary>Reads a time option.</summary>
    /// <param name="text">The value, or <see langword="null"/> when not given.</param>
    /// <param name="zone">The zone of a time without an offset.</param>
    /// <returns>The instant, or <see langword="null"/>.</returns>
    private static DateTimeOffset? ParseTime(string? text, TimeZoneInfo zone) =>
        text is null ? null : TimeArgument.Parse(text, zone);

    /// <summary>Turns an empty or blank value into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
