using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;

namespace Kyberware.Cli.Links;

/// <summary>The control-plane paths the link commands call, and the page size limit of the link list.</summary>
internal static class LinkApi
{
    /// <summary><c>GET</c> lists the links, <c>POST</c> creates one.</summary>
    public const string Links = "/api/v1/links";

    /// <summary><c>POST</c> creates links from NDJSON rows.</summary>
    public const string Bulk = "/api/v1/links/bulk";

    /// <summary><c>GET</c> lists the templates (the 200 newest), <c>POST</c> creates one.</summary>
    public const string Templates = "/api/v1/links/templates";

    /// <summary><c>GET</c> lists the domains of the workspace; the same path as <see cref="DomainApi.Domains"/>.</summary>
    public const string Domains = DomainApi.Domains;

    /// <summary><c>GET</c> lists the registered apps; the same path as <see cref="AppApi.Apps"/>.</summary>
    public const string Apps = AppApi.Apps;

    /// <summary>The largest page the link list accepts; larger values are refused with 400, not clamped.</summary>
    public const int MaxPageSize = 200;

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

    /// <summary>The path of one template: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The template id.</param>
    /// <returns>The path.</returns>
    public static string Template(Guid id) => Templates + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The path of one app (<c>GET</c>); the same path as <see cref="AppApi.App(Guid)"/>.</summary>
    /// <param name="id">The app id.</param>
    /// <returns>The path.</returns>
    public static string App(Guid id) => AppApi.App(id);
}
