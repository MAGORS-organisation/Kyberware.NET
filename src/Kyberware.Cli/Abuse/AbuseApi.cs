using System.Globalization;

using Kyberware.Cli.Overview;

namespace Kyberware.Cli.Abuse;

/// <summary>
/// The control-plane paths of the abuse reports: the workspace's own list, and the instance operator's
/// queue, decisions and link quarantine. Report ids are written in the <c>D</c> format, link ids as
/// invariant decimals. The workspace list the queue names workspaces from is F's <c>WorkspaceApi</c>.
/// </summary>
internal static class AbuseApi
{
    /// <summary>
    /// <c>GET</c> lists the abuse reports against the links of the caller's workspace, oldest first
    /// (<see cref="Status"/>, <see cref="Limit"/>); a key with <c>links:read</c>.
    /// </summary>
    public const string TenantReports = OverviewApi.AbuseReports;

    /// <summary>
    /// <c>GET</c> lists the abuse reports of every workspace, oldest first (<see cref="Status"/>,
    /// <see cref="Limit"/>); the instance operator only.
    /// </summary>
    public const string TriageQueue = "/api/v1/admin/abuse-reports";

    /// <summary>The query parameter that filters both lists by one report status, in lower case.</summary>
    public const string Status = "status";

    /// <summary>The query parameter that caps both lists, 1 to <see cref="MaxLimit"/>.</summary>
    public const string Limit = "limit";

    /// <summary>The most reports one list request returns: the server's default cap; there is no cursor.</summary>
    public const int MaxLimit = 200;

    /// <summary>The start of the operator's link routes, which find a link in any workspace.</summary>
    private const string AdminLinks = "/api/v1/admin/links/";

    /// <summary>The path that records a decision on a report (<c>POST</c>, answers 204).</summary>
    /// <param name="reportId">The report id.</param>
    /// <returns><c>/api/v1/admin/abuse-reports/{id}/decision</c>.</returns>
    public static string Decision(Guid reportId) =>
        TriageQueue + "/" + reportId.ToString("D", CultureInfo.InvariantCulture) + "/decision";

    /// <summary>The path that quarantines a link of any workspace (<c>POST</c>, answers 204 also when nothing changed).</summary>
    /// <param name="linkId">The link id.</param>
    /// <returns><c>/api/v1/admin/links/{id}/quarantine</c>, the id as an invariant decimal.</returns>
    public static string Quarantine(long linkId) =>
        AdminLinks + linkId.ToString(CultureInfo.InvariantCulture) + "/quarantine";

    /// <summary>The path that releases a link from quarantine (<c>POST</c>, answers 204 also when nothing changed).</summary>
    /// <param name="linkId">The link id.</param>
    /// <returns><c>/api/v1/admin/links/{id}/quarantine/release</c>.</returns>
    public static string Release(long linkId) => Quarantine(linkId) + "/release";
}
