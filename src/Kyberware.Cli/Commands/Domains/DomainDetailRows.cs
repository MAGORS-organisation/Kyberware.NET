using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>The label/value rows of <c>kyberware domains get</c>.</summary>
internal static class DomainDetailRows
{
    /// <summary>The <c>Consent mode</c> row of a domain without an override.</summary>
    public const string SameAsWorkspace = "same as the workspace";

    /// <summary>The <c>Apps</c> row when no app is paired with the domain.</summary>
    public const string NoApps = "none";

    /// <summary>The <c>Apps</c> row when the key may not read apps.</summary>
    public const string NotVisible = "not visible to this key";

    /// <summary>
    /// The rows, in order: <c>Host</c>, <c>ID</c>, <c>Status</c>, <c>Default</c>, <c>Ownership</c>,
    /// <c>HTTPS</c>, <c>Apple file</c>, <c>Android file</c>, <c>Last checked</c>, <c>Consent mode</c>, a row for
    /// each default Open Graph value that is set, <c>Apps</c> and <c>Created</c>.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <param name="apps">The apps of the workspace, or <see langword="null"/> when the key may not read them.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<(string Label, string? Value)> For(
        DomainResponse domain,
        IReadOnlyList<AppResponse>? apps,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            ("Host", domain.Host),
            ("ID", domain.Id.ToString("D", CultureInfo.InvariantCulture)),
            ("Status", DomainState.Describe(domain)),
            ("Default", domain.IsDefault ? "yes" : "no"),
            ("Ownership", DomainState.OwnershipText(domain, zone)),
            ("HTTPS", DomainState.CheckWord(domain.TlsStatus ?? string.Empty)),
            ("Apple file", DomainState.CheckWord(domain.AasaStatus ?? string.Empty)),
            ("Android file", DomainState.CheckWord(domain.AssetlinksStatus ?? string.Empty)),
            ("Last checked", DomainColumns.CheckedText(domain, zone)),
            ("Consent mode", ConsentText(domain)),
            .. OgRows(domain.DefaultOg),
            ("Apps", AppsText(domain, apps)),
            ("Created", DisplayFormat.Timestamp(domain.CreatedAt, zone)),
        ];
    }

    /// <summary>The default Open Graph values that are set, each with the name of its member.</summary>
    private static IEnumerable<(string Label, string? Value)> OgRows(OgMeta? og) =>
        from row in new (string Label, string? Value)[]
        {
            ("OG title", og?.Title),
            ("OG description", og?.Description),
            ("OG image", og?.ImageUrl),
            ("OG site name", og?.SiteName),
            ("OG type", og?.Type),
            ("OG Twitter card", og?.TwitterCard),
        }
        where !string.IsNullOrWhiteSpace(row.Value)
        select (row.Label, (string?)TerminalText.Reveal(row.Value.Trim()));

    /// <summary>The <c>Consent mode</c> row.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>The override, or <see cref="SameAsWorkspace"/> when there is none.</returns>
    public static string ConsentText(DomainResponse domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return string.IsNullOrWhiteSpace(domain.ConsentModeOverride) ? SameAsWorkspace : domain.ConsentModeOverride.Trim();
    }

    /// <summary>The <c>Apps</c> row: the titles of the apps paired with the domain.</summary>
    /// <param name="domain">The domain.</param>
    /// <param name="apps">The apps of the workspace, or <see langword="null"/> when the key may not read them.</param>
    /// <returns>
    /// The titles joined with <c>, </c> (for example <c>iOS · com.example.shop, Android · com.example.shop</c>),
    /// <see cref="NoApps"/>, or <see cref="NotVisible"/>.
    /// </returns>
    public static string AppsText(DomainResponse domain, IReadOnlyList<AppResponse>? apps)
    {
        ArgumentNullException.ThrowIfNull(domain);

        if (apps is null)
        {
            return NotVisible;
        }

        List<string> titles = apps
            .Where(app => (app.DomainIds ?? []).Contains(domain.Id))
            .Select(AppDisplay.Title)
            .ToList();
        return titles.Count == 0 ? NoApps : string.Join(", ", titles);
    }
}
