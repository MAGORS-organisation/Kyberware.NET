using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.ApiKeys;

/// <summary>
/// The key the server provisions when it creates the first workspace: an owner key named
/// <c>root-bootstrap</c> (the server's default name) without scopes or expiry. Nothing in the API marks
/// it, so it is recognized by that name; a renamed one is not.
/// </summary>
internal static class BootstrapKey
{
    /// <summary>
    /// The default name of the bootstrap key, the one constant key name that suggested commands use
    /// (<c>kyberware keys revoke root-bootstrap</c>).
    /// </summary>
    public const string DefaultName = "root-bootstrap";

    /// <summary>
    /// Whether a key is the bootstrap key still in place: named <see cref="DefaultName"/> (ignoring case),
    /// role owner, no expiry, and active.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="now">The instant.</param>
    /// <returns><see langword="true"/> for an active owner key named <c>root-bootstrap</c> that never expires.</returns>
    public static bool IsRisk(ApiKeyResponse key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        return string.Equals((key.Name ?? string.Empty).Trim(), DefaultName, StringComparison.OrdinalIgnoreCase)
            && string.Equals((key.Role ?? string.Empty).Trim(), KeyState.OwnerRole, StringComparison.OrdinalIgnoreCase)
            && key.ExpiresAt is null
            && string.Equals(KeyState.Of(key, now), KeyState.Active, StringComparison.Ordinal);
    }
}
