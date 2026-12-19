namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// The document <c>kyberware workspaces delete</c> writes in the JSON, YAML and CSV formats:
/// <c>{"id", "slug", "deleted"}</c>, also when the user kept the workspace.
/// </summary>
/// <param name="Id">The id of the workspace.</param>
/// <param name="Slug">The slug of the workspace, as the server sent it.</param>
/// <param name="Deleted">
/// The state after the command: <see langword="true"/> when the workspace was deleted now or already was;
/// <see langword="false"/> when the user kept it.
/// </param>
internal sealed record WorkspaceDeleteResult(Guid Id, string Slug, bool Deleted);
