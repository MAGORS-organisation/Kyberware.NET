using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// The label/value rows of one link in a table: <c>kyberware links get</c>, and one version of
/// <c>kyberware links versions --version</c>. An absent value is <see langword="null"/>, which the
/// table shows as <c>-</c>.
/// </summary>
internal static class LinkDetailRows
{
    /// <summary>The heading of the section that describes the routing rules.</summary>
    public const string RoutingHeading = "Routing";

    /// <summary>Separates the parts of the Open Graph row.</summary>
    private const string Separator = " · ";

    /// <summary>
    /// The rows of <c>kyberware links get</c>, in this order: Link, ID, Title, Description, Status,
    /// Target URL, Deep link path, Tags, Template, UTM, Open Graph, Starts, Expires, Expired URL,
    /// Quarantined (only when set), QR code, Version, Created, Updated.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="now">The current instant, for the status.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <param name="template">The Template row (<c>&lt;name&gt; (&lt;id&gt;)</c>), or <see langword="null"/> when the link has none.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<(string Label, string? Value)> For(
        LinkResponse link,
        DateTimeOffset now,
        TimeZoneInfo zone,
        string? template)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(zone);

        List<(string Label, string? Value)> rows =
        [
            ("Link", LinkDisplay.ShortLink(link)),
            ("ID", link.Id),
            ("Title", Text(link.Title)),
            ("Description", Text(link.Description)),
            ("Status", LinkStatus.Of(link, now)),
            ("Target URL", Text(link.TargetUrl)),
            ("Deep link path", Text(link.DeeplinkPath)),
            ("Tags", Tags(link.Tags)),
            ("Template", template),
            ("UTM", Utm(link.Utm)),
            ("Open Graph", OpenGraph(link.Og)),
            ("Starts", DisplayFormat.Timestamp(link.StartsAt, zone)),
            ("Expires", DisplayFormat.Timestamp(link.ExpiresAt, zone)),
            ("Expired URL", Text(link.ExpiredUrl)),
        ];

        if (link.QuarantinedAt is DateTimeOffset quarantinedAt)
        {
            rows.Add(("Quarantined", DisplayFormat.Timestamp(quarantinedAt, zone)));
        }

        rows.Add(("QR code", Text(link.QrUrl)));
        rows.Add(("Version", link.Version.ToString(CultureInfo.InvariantCulture)));
        rows.Add(("Created", DisplayFormat.Timestamp(link.CreatedAt, zone)));
        rows.Add(("Updated", DisplayFormat.Timestamp(link.UpdatedAt, zone)));
        return rows;
    }

    /// <summary>
    /// The rows of one version: Version, Changed, By, Note, then the values of the link at that
    /// version: Title, Target URL, Deep link path, Tags, UTM, Active, Starts, Expires, Expired URL.
    /// </summary>
    /// <param name="version">The version as the server returned it.</param>
    /// <param name="snapshot">Its values, read from the snapshot.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<(string Label, string? Value)> ForVersion(
        LinkVersionSummary version,
        VersionSnapshot snapshot,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zone);

        string? active = snapshot.IsActive switch
        {
            true => "yes",
            false => "no",
            null => null,
        };
        return
        [
            ("Version", version.Version.ToString(CultureInfo.InvariantCulture)),
            ("Changed", DisplayFormat.Timestamp(version.ChangedAt, zone)),
            ("By", version.ChangedBy?.ToString("D", CultureInfo.InvariantCulture)),
            ("Note", Text(version.ChangeNote)),
            ("Title", Text(snapshot.Title)),
            ("Target URL", Text(snapshot.TargetUrl)),
            ("Deep link path", Text(snapshot.DeeplinkPath)),
            ("Tags", Tags(snapshot.Tags)),
            ("UTM", Utm(snapshot.Utm)),
            ("Active", active),
            ("Starts", DisplayFormat.Timestamp(snapshot.StartsAt, zone)),
            ("Expires", DisplayFormat.Timestamp(snapshot.ExpiresAt, zone)),
            ("Expired URL", Text(snapshot.ExpiredUrl)),
        ];
    }

    /// <summary>A text value; an empty or blank one counts as absent.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    internal static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>The tags joined with <c>, </c>.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>For example <c>q4, sale</c>, or <see langword="null"/> when there are none.</returns>
    internal static string? Tags(IReadOnlyList<string>? tags) =>
        tags is { Count: > 0 } ? string.Join(", ", tags) : null;

    /// <summary>The UTM parameters as <c>key=value</c>, sorted by key and joined with <c>, </c>.</summary>
    /// <param name="utm">The parameters.</param>
    /// <returns>For example <c>utm_campaign=autumn, utm_source=newsletter</c>, or <see langword="null"/> when there are none.</returns>
    internal static string? Utm(IReadOnlyDictionary<string, string>? utm) =>
        utm is { Count: > 0 }
            ? string.Join(", ", utm.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value))
            : null;

    /// <summary>
    /// The Open Graph metadata as <c>title: … · description: … · image: … · site name: … · type: … ·
    /// twitter card: …</c>, with only the fields that are set.
    /// </summary>
    /// <param name="og">The metadata, or <see langword="null"/>.</param>
    /// <returns>The text, or <see langword="null"/> when no field is set.</returns>
    internal static string? OpenGraph(OgMeta? og)
    {
        if (og is null)
        {
            return null;
        }

        List<string> parts = [];
        AddPart(parts, "title", og.Title);
        AddPart(parts, "description", og.Description);
        AddPart(parts, "image", og.ImageUrl);
        AddPart(parts, "site name", og.SiteName);
        AddPart(parts, "type", og.Type);
        AddPart(parts, "twitter card", og.TwitterCard);
        return parts.Count == 0 ? null : string.Join(Separator, parts);
    }

    /// <summary>Adds <c>&lt;name&gt;: &lt;value&gt;</c> for a field that is set.</summary>
    /// <param name="parts">The parts so far.</param>
    /// <param name="name">The name of the field.</param>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    private static void AddPart(List<string> parts, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(name + ": " + value);
        }
    }
}
