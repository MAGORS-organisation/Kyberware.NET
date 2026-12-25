using System.Globalization;

using Kyberware.Cli.Commands;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The control-plane paths of the workspaces, which the server calls tenants. Workspace ids are written
/// in the <c>D</c> format. Every route except those of <see cref="Own"/> needs the instance operator: an owner
/// key with <c>tenants:write</c> in the workspace that operates the server.
/// </summary>
internal static class WorkspaceApi
{
    /// <summary>
    /// <c>GET</c> lists the workspaces of the server (at most <see cref="ListLimit"/>, deleted ones only
    /// with <see cref="IncludeDeleted"/>); <c>POST</c> creates one.
    /// </summary>
    public const string Tenants = "/api/v1/tenants";

    /// <summary>
    /// <c>GET</c> reads the workspace the caller is signed in to (a key with <c>tenants:read</c>), and
    /// <c>PATCH</c> changes its name and its consent mode (an owner key with <c>tenants:write</c>); the
    /// same path as <see cref="AuthCommands.TenantPath"/>.
    /// </summary>
    public const string Own = AuthCommands.TenantPath;

    /// <summary>The query parameter that adds deleted workspaces to the list: <c>includeDeleted=true</c>.</summary>
    public const string IncludeDeleted = "includeDeleted";

    /// <summary>The most workspaces the server lists in one answer; there is no cursor.</summary>
    public const int ListLimit = 500;

    /// <summary>The path of one workspace: <c>GET</c>, <c>PATCH</c>, <c>DELETE</c>.</summary>
    /// <param name="id">The workspace id.</param>
    /// <returns>The path.</returns>
    public static string Tenant(Guid id) => Tenants + "/" + id.ToString("D", CultureInfo.InvariantCulture);
}
