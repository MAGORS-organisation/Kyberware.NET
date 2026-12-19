using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links list</c>: the links of the workspace, newest first, read page by page until
/// <c>--limit</c> links are collected or the server has no more.
/// </summary>
/// <remarks>
/// <para>
/// Without <c>--status</c> archived and quarantined links are listed too, so they get noticed. A
/// status the server cannot filter on is filtered here: <c>--status active</c>, <c>scheduled</c> and
/// <c>expired</c> ask for switched-on links and keep the ones with that status;
/// <c>quarantined</c> asks for every link and keeps the quarantined ones.
/// </para>
/// <para>
/// The server's search treats <c>%</c> and <c>_</c> as wildcards, so a search that holds one is also
/// checked here: the slug or the title must contain the text, ignoring case. While links are filtered
/// here every page is a full page of 200; otherwise a page asks only for the links still needed.
/// </para>
/// </remarks>
internal sealed class LinkListCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the links of the workspace, newest first.";

    /// <summary>How many links are listed when neither <c>--limit</c> nor <c>--all</c> is given.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The largest <c>--limit</c>.</summary>
    public const int MaxLimit = 100_000;

    /// <summary>The sentence of an empty list without filters.</summary>
    private const string NoLinksYet = "There are no links yet. Create one with `kyberware links create <url>`.";

    /// <summary>The sentence of an empty list with filters.</summary>
    private const string NoLinksMatch = "No links match.";

    /// <summary><c>--search &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _search = new("--search")
    {
        Description = "List only links whose slug or title contains this text, ignoring case.",
        HelpName = "text",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--tag &lt;tag&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _tag = LinkOptionFactory.Tag();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain("List only the links of this domain, by host or id.");

    /// <summary><c>--template &lt;name|id&gt;</c>.</summary>
    private readonly Option<string?> _template = LinkOptionFactory.Template();

    /// <summary><c>--status &lt;status&gt;</c>.</summary>
    private readonly Option<string?> _status = new("--status")
    {
        Description = "List only links with this status: active, scheduled, expired, archived or quarantined.",
        HelpName = "status",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--limit &lt;n&gt;</c>.</summary>
    private readonly Option<int?> _limit = new("--limit")
    {
        Description = "List at most this many links, from 1 to 100000. Default: 50.",
        HelpName = "n",
    };

    /// <summary><c>--all</c>.</summary>
    private readonly Option<bool> _all = new("--all")
    {
        Description = "List every link. Excludes --limit.",
    };

    /// <summary>Creates the options; the shared ones get the wording of this command.</summary>
    private LinkListCommand()
    {
        _tag.Description = "List only links that carry this tag. Repeat the option or separate tags with commas; a link must carry every one.";
        _template.Description = "List only the links created from this template, by name or id.";
    }

    /// <summary>Builds <c>kyberware links list</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkListCommand list = new();
        Command command = new("list", Description);
        command.Options.Add(list._search);
        command.Options.Add(list._tag);
        command.Options.Add(list._domain);
        command.Options.Add(list._template);
        command.Options.Add(list._status);
        command.Options.Add(list._limit);
        command.Options.Add(list._all);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => list.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Lists the links.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string? search = NullIfBlank(parse.GetValue(_search));
        IReadOnlyList<string> tags = LinkOptionParsers.SplitList(parse.GetValue(_tag));
        string? domain = NullIfBlank(parse.GetValue(_domain));
        string? template = parse.GetValue(_template);
        string? status = ParseStatus(parse.GetValue(_status));
        int? limitGiven = parse.GetValue(_limit);
        bool all = parse.GetValue(_all);

        if (all && limitGiven is not null)
        {
            throw new CliException("Use either --limit or --all, not both.", ExitCodes.Usage);
        }

        if (limitGiven is int given && (given < 1 || given > MaxLimit))
        {
            throw new CliException("--limit must be between 1 and 100000.", ExitCodes.Usage);
        }

        int limit = all ? int.MaxValue : limitGiven ?? DefaultLimit;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        Guid? domainId = domain is null ? null : await new DomainResolver(api).ResolveIdAsync(domain, cancellationToken);
        Guid? campaignId = template is null ? null : (await new TemplateResolver(api).ResolveAsync(template, cancellationToken)).Id;

        DateTimeOffset now = context.Now;
        LinkQuery query = new()
        {
            Search = search,
            Tags = tags,
            DomainId = domainId,
            CampaignId = campaignId,
            IsActive = status switch
            {
                null or LinkStatus.Quarantined => null,
                LinkStatus.Archived => false,
                _ => true,
            },
            IncludeQuarantined = status is null or LinkStatus.Quarantined,
        };
        Func<LinkResponse, bool>? filter = Filter(status, search, now);

        List<LinkResponse> items = [];
        bool truncated = false;

        // Without a filter of its own a page asks only for the links still needed; with one, for full pages.
        int PageSize() => filter is null ? Math.Min(LinkApi.MaxPageSize, Math.Max(1, limit - items.Count)) : LinkApi.MaxPageSize;

        await foreach (LinkPage page in LinkPages.ReadAsync(api, query, PageSize, cancellationToken))
        {
            foreach (LinkResponse link in page.Items)
            {
                if (filter is not null && !filter(link))
                {
                    continue;
                }

                if (items.Count >= limit)
                {
                    // A further link would be listed: the limit stopped the listing.
                    truncated = true;
                    break;
                }

                items.Add(link);
            }

            if (truncated || items.Count >= limit)
            {
                truncated |= !string.IsNullOrEmpty(page.NextCursor);
                break;
            }
        }

        bool filtered = search is not null || tags.Count > 0 || domain is not null || template is not null || status is not null;
        IReadOnlyList<Column<LinkResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? LinkColumns.Csv(now)
            : LinkColumns.Table(now, context.LocalTimeZone);
        context.Output.WriteList(items, columns, filtered ? NoLinksMatch : NoLinksYet);

        if (truncated)
        {
            context.Output.Warning(items.Count == 1
                ? "Showing the first link. Add --all or a larger --limit to see more."
                : "Showing the first " + items.Count.ToString(CultureInfo.InvariantCulture) + " links. Add --all or a larger --limit to see more.");
        }

        if (context.Output.Format == OutputFormat.Table && items.Count > 0)
        {
            context.Output.Info(Footer(items, truncated));
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; links · details: kyberware links get &lt;first&gt; · for
    /// scripts: --json</c>, without the count when the limit stopped the listing (the warning names it).
    /// </summary>
    /// <param name="items">The listed links; at least one.</param>
    /// <param name="truncated">Whether the limit stopped the listing.</param>
    /// <returns>The line.</returns>
    private static string Footer(List<LinkResponse> items, bool truncated)
    {
        LinkResponse first = items[0];
        bool severalDomains = items.Select(link => link.DomainId).Distinct().Count() > 1;
        string details = "details: kyberware links get " + (severalDomains ? LinkDisplay.ShortLink(first) : first.Slug)
            + " · for scripts: --json";
        if (truncated)
        {
            return details;
        }

        string count = items.Count == 1 ? "1 link" : items.Count.ToString(CultureInfo.InvariantCulture) + " links";
        return count + " · " + details;
    }

    /// <summary>The filter this command applies to the server's pages, if any.</summary>
    /// <param name="status">The status asked for, or <see langword="null"/>.</param>
    /// <param name="search">The search text, or <see langword="null"/>.</param>
    /// <param name="now">The current instant, for the status.</param>
    /// <returns>The filter, or <see langword="null"/> when the server's answer is taken as it is.</returns>
    private static Func<LinkResponse, bool>? Filter(string? status, string? search, DateTimeOffset now)
    {
        string text = search ?? string.Empty;
        bool wildcard = text.Contains('%', StringComparison.Ordinal) || text.Contains('_', StringComparison.Ordinal);
        if (status is null && !wildcard)
        {
            return null;
        }

        return link => HasStatus(link, status, now) && (!wildcard || Contains(link, text));
    }

    /// <summary>Whether a link has the status asked for.</summary>
    /// <param name="link">The link.</param>
    /// <param name="status">The status, or <see langword="null"/> for any.</param>
    /// <param name="now">The current instant.</param>
    /// <returns><see langword="true"/> when it has.</returns>
    private static bool HasStatus(LinkResponse link, string? status, DateTimeOffset now) => status switch
    {
        null => true,
        LinkStatus.Quarantined => link.QuarantinedAt is not null,
        _ => string.Equals(LinkStatus.Of(link, now), status, StringComparison.Ordinal),
    };

    /// <summary>Whether the slug or the title of a link contains a text, ignoring case.</summary>
    /// <param name="link">The link.</param>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> when one of them contains it.</returns>
    private static bool Contains(LinkResponse link, string text) =>
        link.Slug.Contains(text, StringComparison.OrdinalIgnoreCase)
        || (link.Title?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Reads <c>--status</c>.</summary>
    /// <param name="value">The value, or <see langword="null"/> when not given.</param>
    /// <returns>The status in lower case, or <see langword="null"/>.</returns>
    /// <exception cref="CliException">The value is not a status (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static string? ParseStatus(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string status = value.Trim().ToLowerInvariant();
        return status switch
        {
            LinkStatus.Active or LinkStatus.Scheduled or LinkStatus.Expired or LinkStatus.Archived or LinkStatus.Quarantined => status,
            _ => throw new CliException("--status must be active, scheduled, expired, archived or quarantined.", ExitCodes.Usage),
        };
    }

    /// <summary>Turns an empty or blank value into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
