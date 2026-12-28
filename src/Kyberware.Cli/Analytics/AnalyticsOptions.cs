using System.CommandLine;

using Kyberware.Cli.Commands.Links;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Analytics;

/// <summary>
/// The period and filter options of the statistics commands (<c>stats</c>, <c>watch</c>): <c>--from</c>,
/// <c>--to</c>, <c>--last</c>, <c>--link</c>, <c>--domain</c>, <c>--template</c>, <c>--country</c>,
/// <c>--platform</c> and <c>--include-bots</c>, with the same checks everywhere. Only <c>watch</c> has help texts of
/// its own, for <c>--country</c> and <c>--platform</c>.
/// </summary>
/// <remarks>
/// <para>
/// Reading happens in two steps, so that a command can refuse a usage error (exit code 2) before it
/// resolves the profile: <see cref="ReadWindow"/> and <see cref="ReadFilterInput"/> need no server, and
/// <see cref="ResolveFilterAsync"/> then looks up the link and the template.
/// </para>
/// <para>
/// <c>--platform bot</c> also counts bots: the server marks exactly the crawler clicks as <c>bot</c> and
/// leaves them out unless bots are included, so <c>bot</c> alone would always count 0.
/// <c>--country</c> takes any two letters, as the server stores what its GeoIP database reports
/// (<c>XK</c> included), and the officially assigned three-letter codes.
/// </para>
/// </remarks>
internal sealed class AnalyticsOptions
{
    /// <summary>The platforms the server records, in the order the help names them.</summary>
    public static readonly IReadOnlyList<string> Platforms = ["ios", "android", "desktop", "other", "bot", "unknown"];

    /// <summary>The platform of crawler and bot clicks.</summary>
    private const string BotPlatform = "bot";

    /// <summary>Whether the period options are offered.</summary>
    private readonly bool _window;

    /// <summary>Whether the filter options are offered.</summary>
    private readonly bool _filters;

    /// <summary>Whether <c>--country</c> and <c>--include-bots</c> are offered with the filters.</summary>
    private readonly bool _clickFilters;

    /// <summary>Creates the options of a command.</summary>
    /// <param name="window">Whether the command takes a period: <c>--from</c>, <c>--to</c>, <c>--last</c>.</param>
    /// <param name="filters">Whether the command takes the filters.</param>
    /// <param name="clickFilters">
    /// Whether the filters include <c>--country</c> and <c>--include-bots</c>, which narrow clicks only;
    /// <see langword="false"/> for a report that counts installs alone.
    /// </param>
    public AnalyticsOptions(bool window, bool filters, bool clickFilters = true)
    {
        _window = window;
        _filters = filters;
        _clickFilters = clickFilters;

        From = Text(
            "--from",
            "time",
            "Start of the period: a date or an ISO 8601 time, for example 2026-11-01. Default: 30 days before the end.");
        To = Text("--to", "time", "End of the period: a date includes that whole day. Default: now.");
        Last = Text(
            "--last",
            "duration",
            "Length of the period that ends at --to, for example 24h, 7d or 90d. Default: 30d.");
        Link = Text("--link", "link", "Count only this link: its slug, short URL or id.");
        Domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);
        Template = Text("--template", "template", "Count only the links created from this template (campaign).");
        Country = Text(
            "--country",
            "code",
            "Count only the clicks from this country, for example SK. What else it narrows depends on the report.");
        Platform = Text(
            "--platform",
            "platform",
            "Count only this platform: ios, android, desktop, other, bot or unknown. What else it narrows depends on the report.");
        Platform.CompletionSources.Add(Platforms.ToArray());
        IncludeBots = new Option<bool>("--include-bots")
        {
            Description = "Count the clicks of crawlers and bots too.",
        };
    }

    /// <summary><c>--from &lt;time&gt;</c>.</summary>
    public Option<string?> From { get; }

    /// <summary><c>--to &lt;time&gt;</c>.</summary>
    public Option<string?> To { get; }

    /// <summary><c>--last &lt;duration&gt;</c>.</summary>
    public Option<string?> Last { get; }

    /// <summary><c>--link &lt;link&gt;</c>.</summary>
    public Option<string?> Link { get; }

    /// <summary><c>--domain &lt;host|id&gt;</c>: the domain of <c>--link</c>.</summary>
    public Option<string?> Domain { get; }

    /// <summary><c>--template &lt;template&gt;</c>.</summary>
    public Option<string?> Template { get; }

    /// <summary><c>--country &lt;code&gt;</c>.</summary>
    public Option<string?> Country { get; }

    /// <summary><c>--platform &lt;platform&gt;</c>, with the platforms as completion values.</summary>
    public Option<string?> Platform { get; }

    /// <summary><c>--include-bots</c>.</summary>
    public Option<bool> IncludeBots { get; }

    /// <summary>
    /// Adds the chosen options to a command, in the order of the help: the period (<c>--from</c>,
    /// <c>--to</c>, <c>--last</c>), then the filters (<c>--link</c>, <c>--domain</c>, <c>--template</c>,
    /// <c>--country</c>, <c>--platform</c>, <c>--include-bots</c>).
    /// </summary>
    /// <param name="command">The command.</param>
    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (_window)
        {
            command.Options.Add(From);
            command.Options.Add(To);
            command.Options.Add(Last);
        }

        if (_filters)
        {
            command.Options.Add(Link);
            command.Options.Add(Domain);
            command.Options.Add(Template);
            if (_clickFilters)
            {
                command.Options.Add(Country);
            }

            command.Options.Add(Platform);
            if (_clickFilters)
            {
                command.Options.Add(IncludeBots);
            }
        }
    }

    /// <summary>Reads the period, without any request (<see cref="TimeWindow.Parse"/> in the local time zone).</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="context">The context, for the clock and the local time zone.</param>
    /// <returns>The period.</returns>
    /// <exception cref="CliException">A usage error of the period options (exit code <see cref="ExitCodes.Usage"/>).</exception>
    /// <exception cref="InvalidOperationException">The options were created without the period.</exception>
    public TimeWindow ReadWindow(ParseResult parse, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(context);
        if (!_window)
        {
            throw new InvalidOperationException("These analytics options have no period.");
        }

        return TimeWindow.Parse(parse.GetValue(From), parse.GetValue(To), parse.GetValue(Last), context.Now, context.LocalTimeZone);
    }

    /// <summary>
    /// Reads and checks the filters, without any request, in the order of the help: <c>--link</c> and
    /// <c>--template</c> must name something, <c>--domain</c> needs <c>--link</c>, <c>--country</c> must be a
    /// country code and <c>--platform</c> a known platform.
    /// </summary>
    /// <param name="parse">The parsed command line.</param>
    /// <returns>The checked values; <see cref="AnalyticsFilterInput.None"/> when the options have no filters.</returns>
    /// <exception cref="CliException">A usage error of the filter options (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public AnalyticsFilterInput ReadFilterInput(ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(parse);
        if (!_filters)
        {
            return AnalyticsFilterInput.None;
        }

        string? link = parse.GetValue(Link);
        if (link is not null && string.IsNullOrWhiteSpace(link))
        {
            // The resolver's own text, given before the profile is resolved.
            throw new CliException("Name the link.", ExitCodes.Usage, "Use its slug, its short URL or its id.");
        }

        string? domain = NullIfBlank(parse.GetValue(Domain));
        if (domain is not null && link is null)
        {
            throw new CliException("--domain names the domain of --link, so give --link too.", ExitCodes.Usage);
        }

        string? template = parse.GetValue(Template);
        if (template is not null && string.IsNullOrWhiteSpace(template))
        {
            throw new CliException("Name the template.", ExitCodes.Usage, TemplateResolver.ListHint);
        }

        string? country = _clickFilters ? ParseCountry(parse.GetValue(Country)) : null;
        string? platform = ParsePlatform(parse.GetValue(Platform));
        bool includeBots = (_clickFilters && parse.GetValue(IncludeBots)) || platform == BotPlatform;

        return new AnalyticsFilterInput(link?.Trim(), domain, template?.Trim(), country, platform, includeBots);
    }

    /// <summary>
    /// Looks up the link and the template of the filters. Every read waits out a rate limit, as every read
    /// of the statistics commands does.
    /// </summary>
    /// <param name="input">The checked filters of <see cref="ReadFilterInput"/>.</param>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>
    /// The filters as the API takes them, with the short link (<see cref="LinkDisplay.ShortLink(LinkResponse)"/>)
    /// and the template name as labels; <see cref="AnalyticsFilter.None"/> when the options have no filters.
    /// </returns>
    /// <exception cref="CliException">
    /// The link or the template cannot be found or named (the resolvers' texts, exit code
    /// <see cref="ExitCodes.NotFound"/> or <see cref="ExitCodes.Usage"/>), or the key may not read them
    /// (<see cref="AccessDenied.ReadLinks"/>; a domain list the key may not read keeps the resolver's text).
    /// </exception>
    public async Task<AnalyticsFilter> ResolveFilterAsync(
        AnalyticsFilterInput input,
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(api);
        if (!_filters)
        {
            return AnalyticsFilter.None;
        }

        string? linkId = null;
        string? linkLabel = null;
        Guid? campaignId = null;
        string? templateLabel = null;
        try
        {
            if (input.Link is not null)
            {
                DomainResolver domains = new(api, retryOnRateLimit: true);
                LinkResolver links = new(api, domains, retryOnRateLimit: true);
                ResolvedLink resolved = await links.ResolveAsync(input.Link, input.Domain, cancellationToken);
                linkId = resolved.Link.Id;
                linkLabel = LinkDisplay.ShortLink(resolved.Link);
            }

            if (input.Template is not null)
            {
                TemplateResolver templates = new(api, retryOnRateLimit: true);
                CampaignResponse template = await templates.ResolveAsync(input.Template, cancellationToken);
                campaignId = template.Id;
                templateLabel = template.Name;
            }
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadLinks(ex);
        }

        return new AnalyticsFilter(
            linkId,
            campaignId,
            input.Country,
            input.Platform,
            input.IncludeBots,
            linkLabel,
            templateLabel);
    }

    /// <summary>
    /// Reads <c>--country</c>: two ASCII letters in upper case, or the alpha-2 code of a known alpha-3 code.
    /// </summary>
    /// <param name="value">The value as typed, or <see langword="null"/>.</param>
    /// <returns>The alpha-2 code, or <see langword="null"/> when the option was not given.</returns>
    /// <exception cref="CliException">The value is not a country code (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static string? ParseCountry(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string text = value.Trim();
        if (text.Length == 2 && char.IsAsciiLetter(text[0]) && char.IsAsciiLetter(text[1]))
        {
            return text.ToUpperInvariant();
        }

        if (text.Length == 3 && text.All(char.IsAsciiLetter) && CountryCodes.FromAlpha3(text) is string alpha2)
        {
            return alpha2;
        }

        throw new CliException(
            "\"" + ApiKeyShape.RedactKeys(text) + "\" is not a country code. Use an ISO code such as SK.",
            ExitCodes.Usage);
    }

    /// <summary>Reads <c>--platform</c>: one of <see cref="Platforms"/>, ignoring case.</summary>
    /// <param name="value">The value as typed, or <see langword="null"/>.</param>
    /// <returns>The platform in lower case, or <see langword="null"/> when the option was not given.</returns>
    /// <exception cref="CliException">The value is not a platform (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static string? ParsePlatform(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string text = value.Trim();
        foreach (string platform in Platforms)
        {
            if (string.Equals(text, platform, StringComparison.OrdinalIgnoreCase))
            {
                return platform;
            }
        }

        throw new CliException(
            "\"" + ApiKeyShape.RedactKeys(text) + "\" is not a platform. Use ios, android, desktop, other, bot or unknown.",
            ExitCodes.Usage);
    }

    /// <summary>A text option with one value.</summary>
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

    /// <summary>Turns an empty or blank value into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
