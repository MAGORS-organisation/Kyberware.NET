namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// The scopes an API key can be issued with: the eleven the server grants to control-plane keys, in
/// the order <c>kyberware keys create</c> lists them.
/// </summary>
/// <remarks>
/// The server checks them again and also refuses a scope the issuing key does not hold itself; this
/// list only catches a typo before the request.
/// </remarks>
internal static class KeyScopes
{
    /// <summary>
    /// The grantable scopes: <c>links:read</c>, <c>links:write</c>, <c>domains:read</c>,
    /// <c>domains:write</c>, <c>apps:read</c>, <c>apps:write</c>, <c>tenants:read</c>,
    /// <c>tenants:write</c>, <c>keys:read</c>, <c>keys:write</c> and <c>analytics:read</c>.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "links:read",
        "links:write",
        "domains:read",
        "domains:write",
        "apps:read",
        "apps:write",
        "tenants:read",
        "tenants:write",
        "keys:read",
        "keys:write",
        "analytics:read",
    ];

    /// <summary>Whether a scope is one of <see cref="All"/>.</summary>
    /// <param name="scope">The scope, already trimmed and in lower case.</param>
    /// <returns><see langword="true"/> for a grantable scope.</returns>
    public static bool IsKnown(string scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return All.Contains(scope, StringComparer.Ordinal);
    }
}
