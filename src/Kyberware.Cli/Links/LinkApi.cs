using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>The control-plane paths the link commands call, and the filters and the page size of the link list.</summary>
internal static class LinkApi
{
    /// <summary><c>GET</c> lists the links, <c>POST</c> creates one.</summary>
    public const string Links = "/api/v1/links";

    /// <summary><c>POST</c> creates links from NDJSON rows.</summary>
    public const string Bulk = "/api/v1/links/bulk";

    /// <summary>
    /// <c>GET</c> lists the campaigns, newest first, <c>POST</c> creates one. The commands call a campaign a template.
    /// </summary>
    public const string Campaigns = "/api/v1/campaigns";

    /// <summary><c>GET</c> lists the domains of the workspace; the same path as <see cref="DomainApi.Domains"/>.</summary>
    public const string Domains = DomainApi.Domains;

    /// <summary><c>GET</c> lists the registered apps; the same path as <see cref="AppApi.Apps"/>.</summary>
    public const string Apps = AppApi.Apps;

    /// <summary>The query parameter of the link list that keeps the links of one domain, and the member of a new link with its domain.</summary>
    public const string DomainId = "domain_id";

    /// <summary>
    /// The query parameter of the link list that adds the links quarantined after an abuse report:
    /// <c>include_quarantined=true</c>. Archived links are in the list anyway.
    /// </summary>
    public const string IncludeQuarantined = "include_quarantined";

    /// <summary>The largest page of the link list, as of each list of the API.</summary>
    public const int MaxPageSize = PageLimits.Max;

    /// <summary>The path of one link: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The link id, a decimal string.</param>
    /// <returns>The path.</returns>
    public static string Link(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Links + "/" + Uri.EscapeDataString(id);
    }

    /// <summary>The path that archives a link (<c>POST</c>, no body).</summary>
    /// <param name="id">The link id.</param>
    /// <returns>The path.</returns>
    public static string Archive(string id) => Link(id) + "/archive";

    /// <summary>The path of the version history of a link (<c>GET</c>).</summary>
    /// <param name="id">The link id.</param>
    /// <returns>The path.</returns>
    public static string Versions(string id) => Link(id) + "/versions";

    /// <summary>The path that simulates a click on a link (<c>POST</c>, a read).</summary>
    /// <param name="id">The link id.</param>
    /// <returns>The path.</returns>
    public static string Simulate(string id) => Link(id) + "/simulate";

    /// <summary>The path of one campaign, which is a template for the user: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The template id.</param>
    /// <returns>The path.</returns>
    public static string Campaign(Guid id) => Campaigns + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The path of one app (<c>GET</c>); the same path as <see cref="AppApi.App(Guid)"/>.</summary>
    /// <param name="id">The app id.</param>
    /// <returns>The path.</returns>
    public static string App(Guid id) => AppApi.App(id);
}
