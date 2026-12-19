using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// The columns of a list of links: the table of <c>kyberware links list</c>, and the CSV columns that
/// <c>list</c>, <c>get</c>, <c>create</c>, <c>edit</c> and <c>archive</c> share, so a script reads one
/// shape whichever command wrote it.
/// </summary>
internal static class LinkColumns
{
    /// <summary>
    /// The table columns: <c>Link</c> (the short link), <c>Title</c>, <c>Routing</c> (a summary of the
    /// rules), <c>Status</c> and <c>Updated</c> (local time).
    /// </summary>
    /// <param name="now">The current instant, for the status.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<LinkResponse>> Table(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Link", link => LinkDisplay.ShortLink(link)),
            new("Title", link => LinkDetailRows.Text(link.Title)),
            new("Routing", link => RuleDescriber.Summary(link.RoutingRules)),
            new("Status", link => LinkStatus.Of(link, now)),
            new("Updated", link => DisplayFormat.Timestamp(link.UpdatedAt, zone)),
        ];
    }

    /// <summary>
    /// The CSV columns: <c>id,domain,slug,short_url,title,target_url,status,routing,tags,created_at,updated_at</c>,
    /// with the host as <c>domain</c>, the tags joined with <c>;</c> and the server's times in ISO 8601.
    /// </summary>
    /// <param name="now">The current instant, for the status.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<LinkResponse>> Csv(DateTimeOffset now) =>
    [
        new("id", link => link.Id),
        new("domain", link => link.Host),
        new("slug", link => link.Slug),
        new("short_url", link => link.ShortUrl),
        new("title", link => link.Title),
        new("target_url", link => link.TargetUrl),
        new("status", link => LinkStatus.Of(link, now)),
        new("routing", link => RuleDescriber.Summary(link.RoutingRules)),
        new("tags", link => string.Join(';', link.Tags)),
        new("created_at", link => DisplayFormat.Iso(link.CreatedAt)),
        new("updated_at", link => DisplayFormat.Iso(link.UpdatedAt)),
    ];

    /// <summary>
    /// Writes one link as the document of a machine format: the wire object in JSON and YAML, one row
    /// with the <see cref="Csv(DateTimeOffset)"/> columns in CSV. Writes nothing in the table format,
    /// where the command shows its own lines.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="link">The link.</param>
    /// <param name="now">The current instant, for the status column.</param>
    public static void WriteDocument(IOutputWriter output, LinkResponse link, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(link);

        switch (output.Format)
        {
            case OutputFormat.Csv:
                output.WriteList<LinkResponse>([link], Csv(now));
                break;
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                output.WriteObject(link);
                break;
            default:
                break;
        }
    }
}
