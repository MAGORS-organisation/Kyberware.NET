using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// The columns of the template commands and the text tables show for the members of a template:
/// tags, UTM parameters and Open Graph metadata.
/// </summary>
internal static class TemplateColumns
{
    /// <summary>Separates the Open Graph members in one table cell.</summary>
    private const string Separator = " · ";

    /// <summary>
    /// The CSV columns of every template command: <c>id,name,target_url,rules,tags,created_at</c>.
    /// <c>rules</c> is the number of routing rules, <c>tags</c> are joined with <c>;</c> and
    /// <c>created_at</c> is the server's instant in ISO 8601.
    /// </summary>
    public static IReadOnlyList<Column<LinkTemplateResponse>> Csv { get; } =
    [
        new("id", template => Id(template)),
        new("name", template => template.Name),
        new("target_url", template => template.TargetUrl),
        new("rules", template => template.RoutingRules.Count.ToString(CultureInfo.InvariantCulture)),
        new("tags", template => string.Join(';', template.Tags)),
        new("created_at", template => DisplayFormat.Iso(template.CreatedAt)),
    ];

    /// <summary>
    /// The table columns of <c>kyberware links templates list</c>: <c>Name</c>, <c>ID</c>,
    /// <c>Target URL</c>, <c>Rules</c> (the count, <c>-</c> for none), <c>Tags</c> and <c>Created</c>.
    /// </summary>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<LinkTemplateResponse>> Table(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Name", template => template.Name),
            new("ID", template => Id(template)),
            new("Target URL", template => Present(template.TargetUrl)),
            new("Rules", template => RuleCount(template), AlignRight: true),
            new("Tags", template => Tags(template.Tags)),
            new("Created", template => DisplayFormat.Timestamp(template.CreatedAt, zone)),
        ];
    }

    /// <summary>The id of a template as the commands show it.</summary>
    /// <param name="template">The template.</param>
    /// <returns>The id in the <c>D</c> format, for example <c>0193a7c2-0000-7000-8000-00000000c001</c>.</returns>
    public static string Id(LinkTemplateResponse template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Id.ToString("D", CultureInfo.InvariantCulture);
    }

    /// <summary>The number of routing rules for a table.</summary>
    /// <param name="template">The template.</param>
    /// <returns>The count, or <see langword="null"/> (shown as <c>-</c>) when there are none.</returns>
    public static string? RuleCount(LinkTemplateResponse template)
    {
        ArgumentNullException.ThrowIfNull(template);

        int count = template.RoutingRules.Count;
        return count == 0 ? null : count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Tags for a table: <c>q4, sale</c>.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The tags joined with commas, or <see langword="null"/> when there are none.</returns>
    public static string? Tags(IReadOnlyList<string>? tags) =>
        tags is { Count: > 0 } ? string.Join(", ", tags) : null;

    /// <summary>UTM parameters for a table: <c>utm_campaign=autumn, utm_source=newsletter</c>, sorted by key.</summary>
    /// <param name="utm">The parameters.</param>
    /// <returns>The parameters, or <see langword="null"/> when there are none.</returns>
    public static string? Utm(IReadOnlyDictionary<string, string>? utm)
    {
        if (utm is null || utm.Count == 0)
        {
            return null;
        }

        return string.Join(
            ", ",
            utm.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
    }

    /// <summary>
    /// Open Graph metadata for a table: <c>title: … · description: … · image: … · site name: … · type: …
    /// · twitter card: …</c>, only the members that are set.
    /// </summary>
    /// <param name="og">The metadata.</param>
    /// <returns>The members, or <see langword="null"/> when none is set.</returns>
    public static string? OpenGraph(OgMeta? og)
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

    /// <summary>A text value for a table: <see langword="null"/> (shown as <c>-</c>) when it is blank.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    public static string? Present(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Adds <c>&lt;label&gt;: &lt;value&gt;</c> when the value is set.</summary>
    /// <param name="parts">The parts so far.</param>
    /// <param name="label">The label.</param>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    private static void AddPart(List<string> parts, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(label + ": " + value);
        }
    }
}
