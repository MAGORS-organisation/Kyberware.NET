using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// The columns of the app commands, and the text the commands show for an app's platform, team id and
/// domains.
/// </summary>
internal static class AppColumns
{
    /// <summary>Separates the hosts in one table cell.</summary>
    private const string HostSeparator = ", ";

    /// <summary>
    /// The table columns of <c>kyberware apps list</c>: <c>Platform</c>, <c>Bundle id</c>, <c>Team id</c>
    /// (<c>-</c> on Android), <c>Domains</c>, <c>Store</c> (<see cref="AppDisplay.StoreState"/>: <c>set</c>,
    /// <c>derived</c> or <c>missing</c>; <c>apps get</c> shows the URL) and <c>Created</c>.
    /// </summary>
    /// <param name="domains">The domains of the workspace, for their hosts, or <see langword="null"/> when the key may not read them.</param>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<AppResponse>> Table(IReadOnlyList<DomainResponse>? domains, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Platform", app => AppDisplay.PlatformName(app.Platform ?? string.Empty)),
            new("Bundle id", app => TerminalText.Reveal(app.BundleId ?? string.Empty)),
            new("Team id", TeamId),
            new("Domains", app => DomainsText(app, domains)),
            new("Store", AppDisplay.StoreState),
            new("Created", app => DisplayFormat.Timestamp(app.CreatedAt, zone)),
        ];
    }

    /// <summary>
    /// The CSV columns of <c>apps list</c>, <c>get</c>, <c>add</c> and <c>edit</c>:
    /// <c>id,platform,bundle_id,team_id,store_id,store_url,custom_scheme,app_clip_bundle_id,domains,fingerprints,warnings,created_at</c>.
    /// <c>domains</c> holds the hosts (an id the domain list does not know, or every id when the list is
    /// unknown) and <c>fingerprints</c> the fingerprints, each joined with <c>;</c>; <c>warnings</c> is
    /// the number of the server's warnings; values are as the server sent them.
    /// </summary>
    /// <param name="domains">The domains of the workspace, or <see langword="null"/> when they are unknown.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<AppResponse>> Csv(IReadOnlyList<DomainResponse>? domains) =>
    [
        new("id", Id),
        new("platform", app => app.Platform),
        new("bundle_id", app => app.BundleId),
        new("team_id", app => app.TeamId),
        new("store_id", app => app.StoreId),
        new("store_url", app => app.StoreUrl),
        new("custom_scheme", app => app.CustomScheme),
        new("app_clip_bundle_id", app => app.AppClipBundleId),
        new("domains", app => string.Join(';', DomainNames(app, domains))),
        new("fingerprints", app => string.Join(';', Fingerprints(app))),
        new("warnings", app => Warnings(app).Count.ToString(CultureInfo.InvariantCulture)),
        new("created_at", app => DisplayFormat.Iso(app.CreatedAt)),
    ];

    /// <summary>The id of an app as the commands show it.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The id in the <c>D</c> format.</returns>
    public static string Id(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Id.ToString("D", CultureInfo.InvariantCulture);
    }

    /// <summary>The platform of an app, trimmed and in lower case: <c>ios</c>, <c>android</c> or what the server sent.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The platform.</returns>
    public static string PlatformOf(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return (app.Platform ?? string.Empty).Trim().ToLowerInvariant();
    }

    /// <summary>Whether an app is an iOS app.</summary>
    /// <param name="app">The app.</param>
    /// <returns><see langword="true"/> for an iOS app.</returns>
    public static bool IsIos(AppResponse app) => string.Equals(PlatformOf(app), AppInputs.Ios, StringComparison.Ordinal);

    /// <summary>Whether an app is an Android app.</summary>
    /// <param name="app">The app.</param>
    /// <returns><see langword="true"/> for an Android app.</returns>
    public static bool IsAndroid(AppResponse app) => string.Equals(PlatformOf(app), AppInputs.Android, StringComparison.Ordinal);

    /// <summary>The team id cell: the team id of an iOS app; <see langword="null"/> (shown as <c>-</c>) on Android or when there is none.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The team id, or <see langword="null"/>.</returns>
    public static string? TeamId(AppResponse app) =>
        IsIos(app) && !string.IsNullOrWhiteSpace(app.TeamId) ? app.TeamId.Trim() : null;

    /// <summary>
    /// The domains of an app for a table: its hosts joined with commas; <see langword="null"/> (shown as
    /// <c>-</c>) when it is paired with none; <c>&lt;n&gt; (not visible)</c> when the key may not read the
    /// domain list.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="domains">The domains of the workspace, or <see langword="null"/> when the key may not read them.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    public static string? DomainsText(AppResponse app, IReadOnlyList<DomainResponse>? domains)
    {
        ArgumentNullException.ThrowIfNull(app);

        int count = DomainIds(app).Distinct().Count();
        if (count == 0)
        {
            return null;
        }

        return domains is null
            ? count.ToString(CultureInfo.InvariantCulture) + " (not visible)"
            : string.Join(HostSeparator, DomainNames(app, domains));
    }

    /// <summary>
    /// The domains an app is paired with: the host of each id the domain list holds, in the order of the
    /// list (by host), then the ids it does not hold, in the app's order; every id when the list is unknown.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="domains">The domains of the workspace, or <see langword="null"/> when they are unknown.</param>
    /// <returns>The hosts and ids.</returns>
    public static IReadOnlyList<string> DomainNames(AppResponse app, IReadOnlyList<DomainResponse>? domains)
    {
        ArgumentNullException.ThrowIfNull(app);

        Guid[] paired = [.. DomainIds(app).Distinct()];
        List<string> names = [];
        if (domains is not null)
        {
            names.AddRange(domains.Where(domain => paired.Contains(domain.Id)).Select(domain => domain.Host));
        }

        foreach (Guid id in paired)
        {
            if (domains is null || !domains.Any(domain => domain.Id == id))
            {
                names.Add(id.ToString("D", CultureInfo.InvariantCulture));
            }
        }

        return names;
    }

    /// <summary>The domain ids an app is paired with; empty when the server sent none.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The ids, as the server sent them.</returns>
    public static IReadOnlyList<Guid> DomainIds(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IReadOnlyList<Guid>? ids = app.DomainIds;
        return ids ?? [];
    }

    /// <summary>The fingerprints of an app; empty when the server sent none.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The fingerprints, as the server sent them.</returns>
    public static IReadOnlyList<string> Fingerprints(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IReadOnlyList<string>? fingerprints = app.CertFingerprints;
        return fingerprints ?? [];
    }

    /// <summary>The server's warnings about an app; empty when it sent none.</summary>
    /// <param name="app">The app.</param>
    /// <returns>The warnings, as the server sent them.</returns>
    public static IReadOnlyList<string> Warnings(AppResponse app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IReadOnlyList<string>? warnings = app.Warnings;
        return warnings ?? [];
    }
}
