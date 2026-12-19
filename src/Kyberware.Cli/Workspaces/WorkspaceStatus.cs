using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The lifecycle statuses of a workspace, shown as the server sends them. A suspended or deleted
/// workspace's API keys, SDK keys and sign-ins stop authenticating, and its links answer 404.
/// </summary>
internal static class WorkspaceStatus
{
    /// <summary>The workspace works.</summary>
    public const string Active = "active";

    /// <summary>The workspace is switched off until it is made active again.</summary>
    public const string Suspended = "suspended";

    /// <summary>The workspace is deleted for good; its data stays for the audit trail.</summary>
    public const string Deleted = "deleted";

    /// <summary>Whether a workspace is deleted, ignoring case.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <returns><see langword="true"/> for the status <c>deleted</c>.</returns>
    public static bool IsDeleted(TenantResponse workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return string.Equals(workspace.Status, Deleted, StringComparison.OrdinalIgnoreCase);
    }
}
