using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// How the workspace commands show workspaces: the columns of <c>workspaces list</c>, the CSV columns of
/// every command, and the detail block of a single workspace.
/// </summary>
/// <remarks>
/// JSON and YAML carry the wire <see cref="TenantResponse"/> (<c>id</c>, <c>slug</c>, <c>name</c>,
/// <c>status</c>, <c>consent_mode</c>, <c>created_at</c>). Tables show statuses and consent modes as the values
/// the options take, the time in the local time zone, and in lists the short id (the last 8 hex digits); a
/// detail block shows the whole id, which single sign-on claims and <c>KYBERWARE_INSTANCE_TENANT_ID</c> take.
/// Text the server stored goes through <see cref="TerminalText.Reveal"/>.
/// </remarks>
internal static class WorkspaceColumns
{
    /// <summary>What the <c>Slug</c> column adds for the workspace of the credential in use.</summary>
    public const string Current = " (current)";

    /// <summary>The columns of the <c>workspaces list</c> table, in the server's order (oldest first).</summary>
    /// <param name="zone">The local time zone for <c>Created</c>.</param>
    /// <param name="current">The id of the workspace of the credential in use, or <see langword="null"/> when unknown.</param>
    /// <returns><c>Slug</c>, <c>Name</c>, <c>Status</c>, <c>Consent mode</c>, <c>Created</c>, <c>ID</c>.</returns>
    public static IReadOnlyList<Column<TenantResponse>> Table(TimeZoneInfo zone, Guid? current)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Slug", workspace => WorkspaceDisplay.Slug(workspace) + (workspace.Id == current ? Current : string.Empty)),
            new("Name", workspace => WorkspaceDisplay.Text(workspace.Name)),
            new("Status", workspace => WorkspaceDisplay.Text(workspace.Status)),
            new("Consent mode", workspace => WorkspaceDisplay.Text(workspace.ConsentMode)),
            new("Created", workspace => DisplayFormat.Timestamp(workspace.CreatedAt, zone)),
            new("ID", workspace => ShortId.Of(workspace.Id)),
        ];
    }

    /// <summary>The CSV columns of every workspace command: <c>id,slug,name,status,consent_mode,created_at</c>.</summary>
    /// <returns>The columns; values as the server sent them, the time in ISO 8601.</returns>
    public static IReadOnlyList<Column<TenantResponse>> Csv() =>
    [
        new("id", workspace => workspace.Id.ToString("D", CultureInfo.InvariantCulture)),
        new("slug", workspace => workspace.Slug),
        new("name", workspace => workspace.Name),
        new("status", workspace => workspace.Status),
        new("consent_mode", workspace => workspace.ConsentMode),
        new("created_at", workspace => DisplayFormat.Iso(workspace.CreatedAt)),
    ];

    /// <summary>
    /// The detail block of one workspace: <c>Name</c>, <c>Slug</c>, <c>ID</c> (the whole id), <c>Status</c>,
    /// <c>Consent mode</c> with its meaning, <c>Created</c>.
    /// </summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="zone">The local time zone for <c>Created</c>.</param>
    /// <returns>The rows, in order.</returns>
    public static IReadOnlyList<(string Label, string? Value)> DetailRows(TenantResponse workspace, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            ("Name", WorkspaceDisplay.Text(workspace.Name)),
            ("Slug", WorkspaceDisplay.Slug(workspace)),
            ("ID", workspace.Id.ToString("D", CultureInfo.InvariantCulture)),
            ("Status", WorkspaceDisplay.Text(workspace.Status)),
            ("Consent mode", ConsentModes.Describe(workspace.ConsentMode ?? string.Empty)),
            ("Created", DisplayFormat.Timestamp(workspace.CreatedAt, zone)),
        ];
    }

    /// <summary>
    /// Writes one workspace: the detail block in a table, the wire object in JSON and YAML, one row of
    /// <see cref="Csv"/> in CSV.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="workspace">The workspace.</param>
    /// <param name="zone">The local time zone for <c>Created</c>.</param>
    public static void WriteDocument(IOutputWriter output, TenantResponse workspace, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(zone);

        switch (output.Format)
        {
            case OutputFormat.Table:
                output.WriteDetails(workspace, DetailRows(workspace, zone));
                break;
            case OutputFormat.Csv:
                output.WriteList([workspace], Csv());
                break;
            default:
                output.WriteObject(workspace);
                break;
        }
    }
}
