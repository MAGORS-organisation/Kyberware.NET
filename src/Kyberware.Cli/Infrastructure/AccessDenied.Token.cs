namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The wording of refusals in a token session (single sign-on): the caller has a role from the identity provider
/// and no scopes, so the texts name roles and the identity provider, never scopes.
/// </summary>
internal static partial class AccessDenied
{
    /// <summary>The hint of a refusal for a role that is too low.</summary>
    internal const string TokenRoleHint =
        "Your role comes from the identity provider; ask its administrator to change it. `kyberware whoami` shows the sign-in in use.";

    /// <summary>
    /// The hint of a refusal that every role would have passed, so the server found no workspace or no role for the
    /// sign-in, and of a generic 403.
    /// </summary>
    internal const string TokenWorkspaceHint =
        "Your workspace and role come from the identity provider; ask its administrator. `kyberware whoami` shows the sign-in in use.";

    /// <summary>The message of a 401 in a token session.</summary>
    internal const string TokenRefused = "The server did not accept the single sign-on token.";

    /// <summary>The message of a 403 in a token session that no factory named.</summary>
    internal const string TokenForbidden =
        "This sign-in may not do that: its role is too low, or the server found no active workspace for it.";

    /// <summary>
    /// Words the refusal of a token session by the requirement's lowest role: the role it needs, or, for an action
    /// every role may take, that the server found no workspace or role for the sign-in.
    /// </summary>
    /// <param name="access">What the action needs.</param>
    /// <param name="message">The API key message on entry; the token message on return.</param>
    /// <param name="hint">
    /// <see cref="Hint"/> on entry; <see cref="TokenRoleHint"/> or <see cref="TokenWorkspaceHint"/> on return. The
    /// requirement's alternative is put in front afterwards by <see cref="ForToken"/>.
    /// </param>
    /// <remarks>A requirement with a role this version does not know keeps the API key texts.</remarks>
    static partial void DescribeForToken(AccessRequirement access, ref string message, ref string hint)
    {
        string start = "This sign-in may not " + access.Action;
        if (access.InstanceOperator)
        {
            message = start + ": that needs the owner role in the workspace that operates this Kyberware server.";
            hint = TokenRoleHint;
            return;
        }

        string? needs = access.MinimumRole switch
        {
            AccessRequirement.Owner => "the owner role",
            AccessRequirement.Admin => "the admin or owner role",
            AccessRequirement.Editor => "the editor, admin or owner role",
            _ => null,
        };
        if (needs is not null)
        {
            message = start + ": that needs " + needs + ".";
            hint = TokenRoleHint;
        }
        else if (string.Equals(access.MinimumRole, AccessRequirement.Viewer, StringComparison.Ordinal))
        {
            // Every role may do this, so a 403 means the server found no workspace or no role for the sign-in.
            message = start + ": the server found no active workspace or no role for it.";
            hint = TokenWorkspaceHint;
        }
    }

    /// <summary>
    /// Words a 401 or a generic 403 of a token session: a refused sign-in token, or a refusal no factory named.
    /// </summary>
    /// <param name="status">The HTTP status; only 401 and 403 get a wording.</param>
    /// <param name="profileFlag"><c> --profile &lt;name&gt;</c> or an empty string, for the hint of a 401.</param>
    /// <param name="message">The message; left <see langword="null"/> for any other status.</param>
    /// <param name="hint">The hint; left <see langword="null"/> for any other status.</param>
    static partial void DescribeTokenStatus(int status, string profileFlag, ref string? message, ref string? hint)
    {
        if (status == 401)
        {
            message = TokenRefused;
            hint = "Sign in again with `kyberware login" + profileFlag + "`.";
        }
        else if (status == 403)
        {
            message = TokenForbidden;
            hint = TokenWorkspaceHint;
        }
    }
}
