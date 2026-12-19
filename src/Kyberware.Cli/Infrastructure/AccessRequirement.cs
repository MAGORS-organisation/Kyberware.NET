namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// What a refused action needs, in the parts both kinds of credential are told about: the action, what an API key
/// needs for it, the lowest role that may do it and whether only the instance operator may.
/// <see cref="AccessDenied"/> builds one for every refusal and puts it on <see cref="CliException.Access"/>, so a
/// token session, whose caller has a role and no scopes, can be told about roles instead of scopes.
/// </summary>
/// <param name="Action">What the caller may not do, after "may not", for example <c>read domains</c>.</param>
/// <param name="KeyNeeds">
/// What an API key needs for it, after "that needs", for example <c>a key with the domains:read scope</c>.
/// </param>
/// <param name="MinimumRole">
/// The lowest role that may do it: <see cref="Viewer"/>, <see cref="Editor"/>, <see cref="Admin"/> or
/// <see cref="Owner"/>.
/// </param>
/// <param name="InstanceOperator">Whether only the owner of the workspace that operates the server may do it.</param>
/// <param name="Alternative">
/// A sentence that names another command in backticks, which the hint puts first, for example
/// <c>`kyberware workspace show` shows your own workspace.</c>; <see langword="null"/> for none.
/// </param>
internal sealed record AccessRequirement(
    string Action,
    string KeyNeeds,
    string MinimumRole,
    bool InstanceOperator = false,
    string? Alternative = null)
{
    /// <summary>The lowest role of a workspace.</summary>
    public const string Viewer = "viewer";

    /// <summary>The role above <see cref="Viewer"/>.</summary>
    public const string Editor = "editor";

    /// <summary>The role above <see cref="Editor"/>.</summary>
    public const string Admin = "admin";

    /// <summary>The highest role of a workspace.</summary>
    public const string Owner = "owner";
}
