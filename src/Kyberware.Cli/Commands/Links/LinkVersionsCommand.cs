using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// <c>kyberware links versions &lt;link&gt;</c>: the change history of a link, newest first
/// (<c>GET /api/v1/links/{id}/versions</c>), or one version in full with <c>--version</c>.
/// </summary>
/// <remarks>
/// <para>
/// The list shows the newest versions, <see cref="DefaultLimit"/> without <c>--limit</c>. <c>--version</c> reads the pages
/// until it comes to the version, so it finds each version of the link.
/// </para>
/// <para>
/// The values of a version are in its snapshot, which has the members of a link. JSON and YAML
/// print the versions as the server returned them, snapshot included.
/// </para>
/// </remarks>
internal sealed class LinkVersionsCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Show the change history of a link, newest first.";

    /// <summary>How many versions are listed without <c>--limit</c>.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The largest <c>--limit</c>.</summary>
    public const int MaxLimit = 500;

    /// <summary>The information line after a list that the limit cut.</summary>
    public const string OlderVersions = "There are older versions. Show more with --limit, at most 500.";

    /// <summary>The information line after a list that the largest limit cut.</summary>
    public const string OlderVersionsAtMax = "There are older versions. Show one of them with --version <n>.";

    /// <summary>The warning for a version that the server sends without its values.</summary>
    public const string NoSnapshot = "The stored values of this version cannot be read.";

    /// <summary>The CSV columns.</summary>
    private static readonly Column<LinkVersionResponse>[] CsvColumns =
    [
        new("version", version => version.Version.ToString(CultureInfo.InvariantCulture)),
        new("changed_at", version => DisplayFormat.Iso(version.ChangedAt)),
        new("changed_by", version => version.ChangedBy?.ToString("D", CultureInfo.InvariantCulture)),
        new("change_note", version => version.ChangeNote),
    ];

    /// <summary>
    /// The CSV columns of one version: the list columns, then the values of its snapshot
    /// (<c>title,target_url,deeplink_path,tags,utm,is_active,starts_at,expires_at,expired_url,routing</c>),
    /// with the tags and the UTM parameters (<c>key=value</c>, sorted by key) joined with <c>;</c> and the
    /// times in ISO 8601. A value the snapshot does not hold is empty.
    /// </summary>
    private static readonly Column<LinkVersionResponse>[] VersionCsvColumns =
    [
        .. CsvColumns,
        new("title", version => version.Snapshot?.Title),
        new("target_url", version => version.Snapshot?.TargetUrl),
        new("deeplink_path", version => version.Snapshot?.DeeplinkPath),
        new("tags", version => version.Snapshot is { } link ? string.Join(';', link.Tags) : null),
        new("utm", version => version.Snapshot?.Utm is { Count: > 0 } utm
            ? string.Join(';', utm.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value))
            : null),
        new("is_active", version => version.Snapshot?.IsActive switch
        {
            true => "true",
            false => "false",
            null => null,
        }),
        new("starts_at", version => version.Snapshot?.StartsAt is DateTimeOffset startsAt ? DisplayFormat.Iso(startsAt) : null),
        new("expires_at", version => version.Snapshot?.ExpiresAt is DateTimeOffset expiresAt ? DisplayFormat.Iso(expiresAt) : null),
        new("expired_url", version => version.Snapshot?.ExpiredUrl),
        new("routing", version => version.Snapshot is { } link ? RuleDescriber.Summary(link.RoutingRules) : null),
    ];

    /// <summary>The <c>&lt;link&gt;</c> argument.</summary>
    private readonly Argument<string?> _link = LinkOptionFactory.LinkArgument();

    /// <summary><c>--domain &lt;host|id&gt;</c>.</summary>
    private readonly Option<string?> _domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

    /// <summary><c>--limit &lt;n&gt;</c>.</summary>
    private readonly Option<int?> _limit = new("--limit")
    {
        Description = "Show at most this many versions, from 1 to 500. Default: 50.",
        HelpName = "n",
    };

    /// <summary><c>--version &lt;n&gt;</c>.</summary>
    private readonly Option<int?> _version = new("--version")
    {
        Description = "Show one version in full: its values and routing rules.",
        HelpName = "n",
    };

    /// <summary>Builds <c>kyberware links versions</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        LinkVersionsCommand versions = new();
        Command command = new("versions", Description);
        command.Arguments.Add(versions._link);
        command.Options.Add(versions._domain);
        command.Options.Add(versions._limit);
        command.Options.Add(versions._version);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => versions.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Shows the versions, or one version.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_link) ?? string.Empty;
        string? domainText = context.Parse.GetValue(_domain);
        int? limit = context.Parse.GetValue(_limit);
        int? number = context.Parse.GetValue(_version);

        if (limit is not null && number is not null)
        {
            throw new CliException("Use either --limit or --version, not both.", ExitCodes.Usage);
        }

        if (limit is int given && (given < 1 || given > MaxLimit))
        {
            throw new CliException("--limit must be between 1 and 500.", ExitCodes.Usage);
        }

        if (number is < 1)
        {
            throw new CliException("--version must be 1 or more.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        ResolvedLink resolved = await new LinkResolver(api, new DomainResolver(api)).ResolveAsync(reference, domainText, cancellationToken);
        LinkResponse link = resolved.Link;

        if (number is int wanted)
        {
            return ShowVersion(context, resolved, await ReadUntilAsync(api, link.Id, wanted, cancellationToken), wanted);
        }

        int most = limit ?? DefaultLimit;
        ApiList<LinkVersionResponse> versions =
            await api.GetListAsync<LinkVersionResponse>(LinkApi.Versions(link.Id), null, cancellationToken, most);
        Column<LinkVersionResponse>[] columns = context.Output.Format == OutputFormat.Csv
            ? CsvColumns
            : TableColumns(context.LocalTimeZone);
        context.Output.WriteList(versions.Items, columns, "Link " + LinkDisplay.ShortLink(link) + " has no versions.");

        if (versions.HasMore)
        {
            context.Output.Info(most < MaxLimit ? OlderVersions : OlderVersionsAtMax);
        }

        return ExitCodes.Success;
    }

    /// <summary>Reads the versions, newest first, up to the page that has a version or would have it.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="linkId">The identifier of the link.</param>
    /// <param name="number">The version to look for.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The newest version, and the versions of the last page that was read.</returns>
    /// <remarks>Each version has the full link in it, so only the newest one and the last page stay in memory.</remarks>
    private static async Task<IReadOnlyList<LinkVersionResponse>> ReadUntilAsync(
        KyberwareApiClient api,
        string linkId,
        int number,
        CancellationToken cancellationToken)
    {
        LinkVersionResponse? newest = null;
        IReadOnlyList<LinkVersionResponse> items = [];
        await foreach (PagedResponse<LinkVersionResponse> page in
            api.GetPagesAsync<LinkVersionResponse>(LinkApi.Versions(linkId), null, () => PageLimits.Max, cancellationToken))
        {
            items = page.Items;
            if (items.Count == 0)
            {
                break;
            }

            newest ??= items[0];
            if (items[^1].Version <= number)
            {
                break;
            }
        }

        return newest is null ? items : [newest, .. items];
    }

    /// <summary>Shows one version: its details and its routing rules.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="resolved">The link.</param>
    /// <param name="items">The newest version, and the versions around the one asked for.</param>
    /// <param name="number">The version asked for.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliException">The link has no such version (exit code <see cref="ExitCodes.NotFound"/>).</exception>
    private static int ShowVersion(CliContext context, ResolvedLink resolved, IReadOnlyList<LinkVersionResponse> items, int number)
    {
        string hint = "`kyberware links versions " + LinkDisplay.HintReference(resolved) + "` lists them.";
        int newest = items.Count == 0 ? 0 : items.Max(candidate => candidate.Version);
        if (number > newest)
        {
            throw new CliException(
                "Link " + LinkDisplay.ShortLink(resolved.Link) + " has only " + newest.ToString(CultureInfo.InvariantCulture)
                    + (newest == 1 ? " version." : " versions."),
                ExitCodes.NotFound,
                hint);
        }

        LinkVersionResponse selected = items.FirstOrDefault(candidate => candidate.Version == number)
            ?? throw new CliException(
                "Link " + LinkDisplay.ShortLink(resolved.Link) + " has no version " + number.ToString(CultureInfo.InvariantCulture) + ".",
                ExitCodes.NotFound,
                hint);
        if (context.Output.Format == OutputFormat.Csv)
        {
            // One row with snake_case columns and the server's times in ISO 8601, as every other CSV.
            context.Output.WriteList<LinkVersionResponse>([selected], VersionCsvColumns);
        }
        else
        {
            context.Output.WriteDetails(selected, LinkDetailRows.ForVersion(selected, context.LocalTimeZone));
            if (selected.Snapshot is { } link)
            {
                context.Output.WriteSectionLines(LinkDetailRows.RoutingHeading, RuleDescriber.Describe(link.RoutingRules));
            }
        }

        if (selected.Snapshot is null)
        {
            context.Output.Warning(NoSnapshot);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The table columns: <c>Version</c> (right-aligned), <c>Changed</c> (local time), <c>By</c> (the last 8
    /// characters of the actor id: the ids are UUIDv7, whose first characters are a timestamp shared by
    /// everything created in the same minute, while the end is random) and <c>Note</c>.
    /// </summary>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The columns.</returns>
    private static Column<LinkVersionResponse>[] TableColumns(TimeZoneInfo zone) =>
    [
        new("Version", version => version.Version.ToString(CultureInfo.InvariantCulture), AlignRight: true),
        new("Changed", version => DisplayFormat.Timestamp(version.ChangedAt, zone)),
        new("By", version => version.ChangedBy?.ToString("D", CultureInfo.InvariantCulture)[^8..]),
        new("Note", version => LinkDetailRows.Text(version.ChangeNote)),
    ];
}
