using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Completes the rows of a Firebase Dynamic Links export before the first one is sent or checked: finds their
/// domain and their apps, refuses rows that would get one slug, maps each row to a link, and says once what the
/// user should know about all of them. After an interrupted import it also finds the links that already exist.
/// </summary>
/// <remarks>
/// The file is not trusted. A suggested command holds a value of the file only when it follows the grammar of a
/// bundle id or of a URL scheme; any other text is shown with <see cref="TerminalText.Reveal"/>.
/// </remarks>
internal static class FirebaseImport
{
    /// <summary>The most paths that the notice about paths lists.</summary>
    private const int MaxListedPaths = 3;

    /// <summary>Completes the rows that are pending.</summary>
    /// <param name="context">The context of the invocation, for its output.</param>
    /// <param name="export">The export, with the results of an earlier run (<c>--resume</c>) already applied.</param>
    /// <param name="domains">Finds domains.</param>
    /// <param name="apps">Finds registered apps.</param>
    /// <param name="domainOption">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="activateArchived">Whether archived links are switched on.</param>
    /// <param name="dryRun">Whether the run creates no link.</param>
    /// <param name="hasReport">Whether the run writes a report that the user named.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <returns>A task that completes when every pending row has its link or is marked invalid.</returns>
    /// <exception cref="CliException">
    /// A domain of the links, or the one of <c>--domain</c>, is not a domain of the workspace (exit code
    /// <see cref="ExitCodes.NotFound"/>), or the key may not list domains.
    /// </exception>
    public static async Task CompleteAsync(
        CliContext context,
        FirebaseExport export,
        DomainResolver domains,
        AppResolver apps,
        string? domainOption,
        bool activateArchived,
        bool dryRun,
        bool hasReport,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(apps);

        IOutputWriter output = context.Output;
        WriteColumnNotices(output, export);

        // A row that an earlier run created takes part here too, because its slug is in use.
        RefuseSharedSlugs(
            export.Rows.Where(row => row.IsUsable && row.Row.Status is null or ImportRowResult.Skipped),
            oneDomain: domainOption is not null);
        List<FirebaseRow> pending = export.Rows.Where(row => row.Row.IsPending).ToList();
        Dictionary<string, Destination> destinations = await FindDomainsAsync(pending, domains, domainOption, cancellationToken);
        IReadOnlyList<AppResponse>? registered = await FindAppsAsync(output, pending, apps, cancellationToken);

        List<MappedRow> links = [];
        foreach (FirebaseRow row in pending)
        {
            FirebaseMapping mapping = FirebaseLinkMapper.Map(
                row,
                Find(registered, AppInputs.Ios, row[FirebaseField.IosBundleId]),
                Find(registered, AppInputs.Android, row[FirebaseField.AndroidPackage]),
                activateArchived);
            if (mapping.NotImported.Count > 0)
            {
                row.Row.Note = "Not imported: " + string.Join(", ", mapping.NotImported.Select(FirebaseFields.Name)) + ".";
            }

            row.Row.Link = mapping.Link;
            links.Add(new MappedRow(row, mapping.NotImported, destinations[row.Host]));
        }

        WriteFieldNotice(output, links);
        if (registered is not null)
        {
            WriteAppNotices(output, links, registered);
        }

        WriteLinkNotices(output, links, activateArchived, dryRun, hasReport);
    }

    /// <summary>
    /// Looks for the links of the rows that an earlier import sent without getting a result, and skips each row whose
    /// link exists. The other rows are sent: every row has a slug of its own, so none can make a second link.
    /// </summary>
    /// <param name="context">The context of the invocation, for its output.</param>
    /// <param name="api">The API client.</param>
    /// <param name="export">The export, with a link and a domain in every pending row.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <returns>A task that completes when every such row was looked at, or after a warning when the key may not read links.</returns>
    public static async Task SkipExistingAsync(CliContext context, KyberwareApiClient api, FirebaseExport export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(export);

        FirebaseRow[] rows = export.Rows.Where(row => row.Row is { IsPending: true, MayExist: true }).ToArray();
        if (rows.Length > 0)
        {
            context.Output.Info("Looking for the links of " + BulkImporter.Rows(rows.Length) + " with an unknown result.");
        }

        foreach (FirebaseRow row in rows)
        {
            LinkResponse? link;
            try
            {
                link = await UnknownRowSettler.FindAsync(api, row.Row, cancellationToken);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 403)
            {
                context.Output.Warning(
                    "This API key lacks the links:read scope, so the links of the rows with an unknown result were not looked up.");
                return;
            }

            // Another link can have the slug. The row is then sent, and the server says that the slug is taken.
            if (link is not null && FirebaseLinkMapper.IsMadeFrom(link, row))
            {
                row.Row.MarkSkipped(link.Id, link.ShortUrl, UnknownRowSettler.FoundDetail);
            }
        }
    }

    /// <summary>Warns about columns that the export guide does not list and about fields without a column.</summary>
    /// <param name="output">The output.</param>
    /// <param name="export">The export.</param>
    private static void WriteColumnNotices(IOutputWriter output, FirebaseExport export)
    {
        if (export.UnknownColumns.Count > 0)
        {
            output.Warning("Unknown columns ignored: " + string.Join(", ", export.UnknownColumns.Select(TerminalText.Reveal)) + ".");
        }

        if (export.MissingColumns.Count > 0)
        {
            output.Warning("The file has no column for: " + string.Join(", ", export.MissingColumns.Select(FirebaseFields.Name)) + ".");
        }
    }

    /// <summary>
    /// Refuses every pending row whose slug another row has too. Only one of them can keep the address, and only
    /// the user knows which one.
    /// </summary>
    /// <param name="rows">The rows that are pending or that an earlier run created.</param>
    /// <param name="oneDomain">Whether one domain serves all of them; otherwise each host serves its own.</param>
    private static void RefuseSharedSlugs(IEnumerable<FirebaseRow> rows, bool oneDomain)
    {
        foreach (IGrouping<(string Host, string Slug), FirebaseRow> group in rows.GroupBy(row => (oneDomain ? string.Empty : row.Host, row.Slug)))
        {
            FirebaseRow[] rivals = group.ToArray();
            for (int i = 0; i < rivals.Length && rivals.Length > 1; i++)
            {
                ImportRow row = rivals[i].Row;
                ImportRow other = rivals[i == 0 ? 1 : 0].Row;
                if (row.IsPending)
                {
                    row.MarkInvalid(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The slug \"{group.Key.Slug}\" is also the slug of row {other.Number} ({TerminalText.Reveal(other.Ref)}). "
                            + $"Kyberware ignores upper and lower case and the path before the slug. Keep only one of these rows."));
                }
            }
        }
    }

    /// <summary>Finds the domain that will serve the links of each host, and names it in rows that no option names one for.</summary>
    /// <param name="rows">The pending rows.</param>
    /// <param name="domains">Finds domains.</param>
    /// <param name="domainOption">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <returns>The domain by the host of the short links.</returns>
    /// <remarks>
    /// The default domain is never taken: a file of <c>page.link</c> addresses would silently move to a domain
    /// that nobody named.
    /// </remarks>
    /// <exception cref="CliException">A domain is not one of the workspace, or the key may not list domains.</exception>
    private static async Task<Dictionary<string, Destination>> FindDomainsAsync(
        List<FirebaseRow> rows,
        DomainResolver domains,
        string? domainOption,
        CancellationToken cancellationToken)
    {
        string[] hosts = rows.Select(row => row.Host).Distinct(StringComparer.Ordinal).ToArray();
        if (hosts.Length == 0)
        {
            return [];
        }

        if (domainOption is not null)
        {
            // An id is used as it is, as everywhere; its host only makes the notices better.
            Destination chosen = Guid.TryParse(domainOption.Trim(), out Guid id)
                ? new Destination(id, (await domains.TryGetAsync(id, cancellationToken))?.Host)
                : Destination.Of(await domains.ResolveAsync(domainOption, cancellationToken));
            return hosts.ToDictionary(host => host, _ => chosen, StringComparer.Ordinal);
        }

        IReadOnlyList<DomainResponse> all = await domains.ListAsync(cancellationToken);
        Dictionary<string, Destination> found = new(StringComparer.Ordinal);
        foreach (string host in hosts)
        {
            if (all.FirstOrDefault(domain => DomainResolver.SameHost(domain.Host, host)) is { } domain)
            {
                found[host] = Destination.Of(domain);
            }
        }

        string[] unknown = hosts.Where(host => !found.ContainsKey(host)).ToArray();
        if (unknown.Length > 0)
        {
            throw new CliException(
                "The short links are on " + string.Join(", ", unknown)
                    + (unknown.Length == 1 ? ", which is not a domain" : ", which are not domains") + " of this workspace.",
                ExitCodes.NotFound,
                "Name the domain that will serve them with --domain <host>.");
        }

        foreach (FirebaseRow row in rows)
        {
            row.Row.DomainReference = row.Host;
        }

        return found;
    }

    /// <summary>Reads the registered apps when a row names an app.</summary>
    /// <param name="output">The output.</param>
    /// <param name="rows">The pending rows.</param>
    /// <param name="apps">Finds registered apps.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The apps; <see langword="null"/> when no row names one or, after a warning, when the key may not list them.</returns>
    private static async Task<IReadOnlyList<AppResponse>?> FindAppsAsync(
        IOutputWriter output,
        List<FirebaseRow> rows,
        AppResolver apps,
        CancellationToken cancellationToken)
    {
        if (!rows.Any(row => row[FirebaseField.IosBundleId] is not null || row[FirebaseField.AndroidPackage] is not null))
        {
            return null;
        }

        IReadOnlyList<AppResponse>? registered = await apps.TryListAsync(cancellationToken);
        if (registered is null)
        {
            output.Warning("This API key lacks the apps:read scope, so the apps of the links were not checked.");
        }

        return registered;
    }

    /// <summary>The registered app with a bundle id: the one that equals it, else one that differs only in case.</summary>
    /// <param name="registered">The registered apps, or <see langword="null"/> when they are not known.</param>
    /// <param name="platform">The platform.</param>
    /// <param name="bundleId">The bundle id or package name, or <see langword="null"/>.</param>
    /// <returns>The app, or <see langword="null"/>.</returns>
    private static AppResponse? Find(IReadOnlyList<AppResponse>? registered, string platform, string? bundleId)
    {
        AppResponse[] candidates = (registered ?? [])
            .Where(app => string.Equals(app.Platform.Trim(), platform, StringComparison.OrdinalIgnoreCase)
                && string.Equals(app.BundleId, bundleId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return candidates.FirstOrDefault(app => string.Equals(app.BundleId, bundleId, StringComparison.Ordinal)) ?? candidates.FirstOrDefault();
    }

    /// <summary>Warns about the values that have no place, with the number of rows for each field.</summary>
    /// <param name="output">The output.</param>
    /// <param name="links">The links that will be sent.</param>
    private static void WriteFieldNotice(IOutputWriter output, List<MappedRow> links)
    {
        string[] fields = links
            .SelectMany(link => link.NotImported)
            .CountBy(field => field)
            .OrderByDescending(field => field.Value)
            .ThenBy(field => field.Key)
            .Select(field => FirebaseFields.Name(field.Key) + " in " + BulkImporter.Rows(field.Value))
            .ToArray();
        if (fields.Length > 0)
        {
            output.Warning("Not imported, because the new links have no place for them: " + string.Join(", ", fields) + ".");
        }
    }

    /// <summary>Warns once per app that does not open the links yet, or whose URL scheme differs from the one of the links.</summary>
    /// <param name="output">The output.</param>
    /// <param name="links">The links that will be sent.</param>
    /// <param name="registered">The registered apps.</param>
    private static void WriteAppNotices(IOutputWriter output, List<MappedRow> links, IReadOnlyList<AppResponse> registered)
    {
        foreach (IGrouping<(string Platform, string BundleId), AppUse> uses in links.SelectMany(AppsOf).GroupBy(use => (use.Platform, use.BundleId)))
        {
            Destination[] destinations = uses.Select(use => use.Destination).Distinct().ToArray();
            string[] schemes = uses.Select(use => use.Scheme).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            (string platform, string bundleId) = uses.Key;
            if (Find(registered, platform, bundleId) is not { } app)
            {
                string? scheme = schemes.FirstOrDefault(Uri.CheckSchemeName);
                output.Warning(
                    "The " + AppDisplay.PlatformName(platform) + " app " + bundleId
                        + " is not registered in this workspace, so its links do not open the app. Register it with `kyberware apps add "
                        + platform + " " + bundleId
                        + (platform == AppInputs.Ios ? " --team-id <team-id>" : " --fingerprint <sha256>")
                        + (scheme is null ? string.Empty : " --custom-scheme " + scheme)
                        + " --domain " + string.Join(',', destinations.Select(destination => destination.Name)) + "`.");
                continue;
            }

            foreach (Destination destination in destinations.Where(destination => !app.DomainIds.Contains(destination.Id)))
            {
                output.Warning(AppDisplay.NotPairedWarning(app, destination.Name));
            }

            foreach (string scheme in schemes.Where(scheme => !string.Equals(scheme, app.CustomScheme, StringComparison.OrdinalIgnoreCase)))
            {
                output.Warning(
                    "The links name the URL scheme " + TerminalText.Reveal(scheme) + " for the iOS app " + TerminalText.Reveal(app.BundleId)
                        + ", but the app has "
                        + (string.IsNullOrWhiteSpace(app.CustomScheme) ? "none" : "the scheme " + TerminalText.Reveal(app.CustomScheme))
                        + " in this workspace."
                        + (Uri.CheckSchemeName(scheme)
                            ? " Set it with `kyberware apps edit " + AppDisplay.Reference(app, registered) + " --custom-scheme " + scheme + "`."
                            : string.Empty));
            }
        }
    }

    /// <summary>The apps that one link names.</summary>
    /// <param name="link">The link.</param>
    /// <returns>The iOS app, then the Android app.</returns>
    private static IEnumerable<AppUse> AppsOf(MappedRow link)
    {
        if (link.Row[FirebaseField.IosBundleId] is { } iosApp)
        {
            yield return new AppUse(AppInputs.Ios, iosApp, link.Row[FirebaseField.IosCustomScheme], link.Destination);
        }

        if (link.Row[FirebaseField.AndroidPackage] is { } androidApp)
        {
            yield return new AppUse(AppInputs.Android, androidApp, null, link.Destination);
        }
    }

    /// <summary>Says how many links show their name, had a path, are switched off or get another address.</summary>
    /// <param name="output">The output.</param>
    /// <param name="links">The links that will be sent.</param>
    /// <param name="activateArchived">Whether archived links are switched on.</param>
    /// <param name="dryRun">Whether the run creates no link, so that its report has no new address.</param>
    /// <param name="hasReport">Whether the run writes a report that the user named.</param>
    private static void WriteLinkNotices(IOutputWriter output, List<MappedRow> links, bool activateArchived, bool dryRun, bool hasReport)
    {
        int named = links.Count(link => link.Row[FirebaseField.LinkName] is not null && link.Row[FirebaseField.SocialTitle] is null);
        if (named > 0)
        {
            output.Warning(Links(named, "has a name", "have a name") + " but no social title. Link previews show the name.");
        }

        // On another host the whole address changes, which the last notice says.
        foreach (IGrouping<Destination, MappedRow> host in links
            .Where(link => link.KeepsHost && link.Row.PathPrefix.Length > 0)
            .GroupBy(link => link.Destination))
        {
            int count = host.Count();
            string[] paths = host.Select(link => "/" + TerminalText.Reveal(link.Row.PathPrefix)).Distinct(StringComparer.Ordinal).ToArray();
            output.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"{count} short {(count == 1 ? "link has" : "links have")} a path before the slug ({string.Join(", ", paths.Take(MaxListedPaths))}"
                    + $"{(paths.Length > MaxListedPaths ? $" and {paths.Length - MaxListedPaths} more" : string.Empty)}). "
                    + $"Kyberware serves a link only at https://{host.Key.Name}/<slug>. "
                    + $"Redirect the old {(count == 1 ? "address" : "addresses")} in your reverse proxy."));
        }

        int archived = activateArchived ? 0 : links.Count(link => link.Row.Archived);
        if (archived > 0)
        {
            output.Info(
                Links(archived, "is archived in Firebase and is", "are archived in Firebase and are")
                    + " imported switched off. Add --activate-archived to import " + (archived == 1 ? "it" : "them") + " switched on.");
        }

        int moved = links.Count(link => link.Destination.Host is not null && (!link.KeepsHost || link.Row.PathPrefix.Length > 0));
        if (moved > 0)
        {
            output.Info(
                "The address of " + Links(moved, "changes", "changes") + ". "
                    + (dryRun ? "When you import the file with --report <path>, the report" : "The report")
                    + " lists the old address as ref and the new one as short_url."
                    + (dryRun || hasReport ? string.Empty : " Add --report <path> to keep it."));
        }
    }

    /// <summary>"1 link …" or "n links …" with the verb that fits.</summary>
    /// <param name="count">The number of links.</param>
    /// <param name="singular">The rest of the phrase after "1 link".</param>
    /// <param name="plural">The rest of the phrase after "n links".</param>
    /// <returns>The phrase.</returns>
    private static string Links(int count, string singular, string plural) =>
        count == 1 ? "1 link " + singular : count.ToString(CultureInfo.InvariantCulture) + " links " + plural;

    /// <summary>The domain that will serve links.</summary>
    /// <param name="Id">Its id.</param>
    /// <param name="Host">Its host, or <see langword="null"/> when the key may not list domains.</param>
    private sealed record Destination(Guid Id, string? Host)
    {
        /// <summary>How a message or a command names the domain: by its host, else by its id.</summary>
        public string Name => Host ?? Id.ToString("D", CultureInfo.InvariantCulture);

        /// <summary>The destination for a domain of the workspace.</summary>
        /// <param name="domain">The domain.</param>
        /// <returns>The destination.</returns>
        public static Destination Of(DomainResponse domain) => new(domain.Id, domain.Host);
    }

    /// <summary>A row with a link that will be sent.</summary>
    /// <param name="Row">The row.</param>
    /// <param name="NotImported">The fields without a place in the link.</param>
    /// <param name="Destination">The domain that will serve the link.</param>
    private sealed record MappedRow(FirebaseRow Row, IReadOnlyList<FirebaseField> NotImported, Destination Destination)
    {
        /// <summary>Whether the link stays on the host it had in Firebase.</summary>
        public bool KeepsHost => Destination.Host is { } host && DomainResolver.SameHost(host, Row.Host);
    }

    /// <summary>One link that names one app.</summary>
    /// <param name="Platform">The platform of the app.</param>
    /// <param name="BundleId">The bundle id or package name in the row.</param>
    /// <param name="Scheme">The URL scheme in the row, or <see langword="null"/>.</param>
    /// <param name="Destination">The domain that will serve the link.</param>
    private sealed record AppUse(string Platform, string BundleId, string? Scheme, Destination Destination);
}
