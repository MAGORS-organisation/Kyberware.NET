using System.Globalization;

using Kyberware.Cli.Http;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The failures of the workspace commands, worded by the CLI instead of translated from the server's
/// problem documents, whose details speak of tenants, the instance and configuration keys. Every message
/// names a workspace by the slug the server returned; a failure built from an API answer carries it as the
/// inner exception, so <c>--verbose</c> shows the request line.
/// </summary>
internal static class WorkspaceProblems
{
    /// <summary>The hint that names the list of workspaces.</summary>
    public const string ListHint = "`kyberware workspaces list --all` shows the workspaces.";

    /// <summary>What the hint of a reference not found adds when the list stopped at the server's cap.</summary>
    public const string ListCapHint = "The server lists only its 500 oldest workspaces; name a newer one by its id.";

    /// <summary>The hint of a refusal for the workspace that operates the server.</summary>
    private const string OperatorSetting =
        "let another workspace operate the server first: set KYBERWARE_INSTANCE_TENANT_ID (Helm: control.config.instanceTenantId)"
        + " to that workspace's id and restart the server.";

    /// <summary>There is no workspace with an id (M2).</summary>
    /// <param name="id">The id as typed, parsed.</param>
    /// <param name="cause">The 404 answer, or <see langword="null"/>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException NotFoundById(Guid id, Exception? cause = null) =>
        new(
            "There is no workspace with the id " + id.ToString("D", CultureInfo.InvariantCulture) + ".",
            ExitCodes.NotFound,
            ListHint,
            cause);

    /// <summary>No workspace has a slug or an id that matches a reference (M3).</summary>
    /// <param name="text">The reference as typed; redacted and revealed here.</param>
    /// <param name="listAtCap">Whether the list held the most workspaces the server lists, so newer ones were missing.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException NotFound(string text, bool listAtCap)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new CliException(
            "There is no workspace " + WorkspaceInputs.Echo(text.Trim()) + " on this server.",
            ExitCodes.NotFound,
            listAtCap ? ListHint + " " + ListCapHint : ListHint);
    }

    /// <summary>The workspace is deleted, so it cannot be changed (M8).</summary>
    /// <param name="slug">The slug of the workspace.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException Deleted(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);

        return new CliException(
            "Workspace " + slug + " is deleted, so it cannot be changed.",
            ExitCodes.InvalidData,
            "A deleted workspace cannot be restored; create a new one with `kyberware workspaces create <new-slug>`.");
    }

    /// <summary>The workspace operates the server, so it cannot be suspended or deleted (M9).</summary>
    /// <param name="slug">The slug of the workspace.</param>
    /// <param name="verb"><c>suspend</c> or <c>delete</c>.</param>
    /// <param name="cause">The server's 409 answer, or <see langword="null"/> when the CLI refused before asking.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException OperatorProtected(string slug, string verb, Exception? cause)
    {
        ArgumentNullException.ThrowIfNull(slug);

        return new CliException(
            "Workspace " + slug + " operates this Kyberware server, so it cannot be " + Participle(verb) + ".",
            ExitCodes.InvalidData,
            "To " + verb + " it, " + OperatorSetting,
            cause);
    }

    /// <summary>The workspace is no longer there (M10): a <c>PATCH</c> or <c>DELETE</c> was answered 404.</summary>
    /// <param name="slug">The slug of the workspace.</param>
    /// <param name="cause">The 404 answer.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException Gone(string slug, KyberwareApiException cause)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(cause);

        return new CliException(
            "Workspace " + slug + " is no longer there; it may have been deleted meanwhile.",
            ExitCodes.NotFound,
            ListHint,
            cause);
    }

    /// <summary>The server no longer has the workspace of the credential in use (M11).</summary>
    /// <param name="cause">The 404 answer.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException OwnGone(KyberwareApiException cause)
    {
        ArgumentNullException.ThrowIfNull(cause);

        return new CliException(
            "The server no longer has the workspace of this key.",
            ExitCodes.NotFound,
            "Check the sign-in with `kyberware whoami`.",
            cause);
    }

    /// <summary>The slug is taken (M12): slugs are unique on the server and never used again.</summary>
    /// <param name="slug">The folded slug that was sent.</param>
    /// <param name="cause">The 409 answer.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException SlugTaken(string slug, KyberwareApiException cause)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(cause);

        return new CliException(
            "The slug " + slug + " is taken: workspace slugs are unique on the server and are never used again, even after a"
                + " workspace is deleted.",
            ExitCodes.InvalidData,
            "Choose another slug; `kyberware workspaces list --all` shows the slugs in use.",
            cause);
    }

    /// <summary>The server runs in self-service mode, which allows only one workspace (M13).</summary>
    /// <param name="cause">The 409 answer.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException SingleWorkspace(KyberwareApiException cause)
    {
        ArgumentNullException.ThrowIfNull(cause);

        return new CliException(
            "This server runs in self-service mode, which allows only one workspace (deleted ones aside).",
            ExitCodes.InvalidData,
            "To run several workspaces, set KYBERWARE_INSTANCE_TENANT_ID (Helm: control.config.instanceTenantId) on the server"
                + " to the id that `kyberware workspace show` prints, and restart the server.",
            cause);
    }

    /// <summary>
    /// The workspace is the only one of the server that is not deleted, so suspending or deleting it would
    /// lock everybody out (M14).
    /// </summary>
    /// <param name="slug">The slug of the workspace.</param>
    /// <param name="verb"><c>suspend</c> or <c>delete</c>.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.InvalidData"/>.</returns>
    public static CliException LastWorkspace(string slug, string verb)
    {
        ArgumentNullException.ThrowIfNull(slug);

        return new CliException(
            "Workspace " + slug + " is the only workspace of this server that is not deleted, so it cannot be " + Participle(verb)
                + ": no key or sign-in would work afterwards, and nobody could manage the server.",
            ExitCodes.InvalidData,
            "Keep it: a Kyberware server needs one working workspace. Create its successor first with"
                + " `kyberware workspaces create <new-slug>`.");
    }

    /// <summary>
    /// The failure of a create request that ended without an answer: no answer after the retries, or
    /// Ctrl+C while it was under way. The workspace may exist all the same, so the hint says how to see.
    /// </summary>
    /// <param name="cause">
    /// The failure: a <see cref="CliException"/> keeps its message and exit code; an
    /// <see cref="OperationCanceledException"/> becomes <c>The command was cancelled.</c> with exit code
    /// <see cref="ExitCodes.Cancelled"/>.
    /// </param>
    /// <param name="slug">The folded slug that was sent.</param>
    /// <returns>The failure, with the cause attached.</returns>
    public static CliException MaybeCreated(Exception cause, string slug)
    {
        ArgumentNullException.ThrowIfNull(cause);
        ArgumentNullException.ThrowIfNull(slug);

        string hint = "The workspace may have been created all the same; `kyberware workspaces list` shows whether " + slug + " exists.";
        return cause is CliException failure
            ? new CliException(failure.Message, failure.ExitCode, hint, failure)
            : new CliException("The command was cancelled.", ExitCodes.Cancelled, hint, cause);
    }

    /// <summary>The participle of a verb of the operator protection: <c>suspended</c> or <c>deleted</c>.</summary>
    /// <param name="verb"><c>suspend</c> or <c>delete</c>.</param>
    /// <returns>The participle.</returns>
    private static string Participle(string verb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        return verb.EndsWith('e') ? verb + "d" : verb + "ed";
    }
}
