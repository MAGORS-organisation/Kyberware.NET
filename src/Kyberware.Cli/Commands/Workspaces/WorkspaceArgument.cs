using System.CommandLine;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// The arguments of the workspace commands: <c>&lt;workspace&gt;</c>, which names an existing workspace
/// (<see cref="Kyberware.Cli.Workspaces.WorkspaceResolver"/>), and <c>&lt;slug&gt;</c> of
/// <c>workspaces create</c>.
/// </summary>
internal static class WorkspaceArgument
{
    /// <summary>The help text of every <c>&lt;workspace&gt;</c> argument.</summary>
    public const string Description = "The workspace: its slug, its id or the last 8 characters of its id.";

    /// <summary>The help text of the <c>&lt;slug&gt;</c> argument of <c>workspaces create</c>.</summary>
    public const string SlugDescription =
        "The slug of the new workspace: 3 to 64 lower-case letters, digits, hyphens or underscores. It cannot be changed later and is"
        + " never used again, even after the workspace is deleted.";

    /// <summary>Creates the <c>&lt;workspace&gt;</c> argument.</summary>
    /// <returns>The argument; exactly one value.</returns>
    public static Argument<string?> Create() =>
        new("workspace")
        {
            Description = Description,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>Creates the <c>&lt;slug&gt;</c> argument of <c>workspaces create</c>.</summary>
    /// <returns>The argument; exactly one value.</returns>
    public static Argument<string?> NewSlug() =>
        new("slug")
        {
            Description = SlugDescription,
            Arity = ArgumentArity.ExactlyOne,
        };
}
