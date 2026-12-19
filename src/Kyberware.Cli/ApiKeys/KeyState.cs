using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.ApiKeys;

/// <summary>
/// The state of an API key at an instant, its expiry as shown, and whether it can manage API keys.
/// </summary>
/// <remarks>
/// Managing keys needs an active owner key whose scopes are empty (every scope of the role) or hold
/// <c>keys:write</c>. Nothing restores key management once no such key is left, so the CLI watches for
/// the last one.
/// </remarks>
internal static class KeyState
{
    /// <summary>The key authenticates.</summary>
    public const string Active = "active";

    /// <summary>The key passed its <c>expires_at</c>.</summary>
    public const string Expired = "expired";

    /// <summary>The key was revoked.</summary>
    public const string Revoked = "revoked";

    /// <summary>What <see cref="ExpiresText"/> shows for a key without an expiry.</summary>
    public const string Never = "never";

    /// <summary>The role that may manage API keys.</summary>
    public const string OwnerRole = "owner";

    /// <summary>The scope that creating and revoking API keys needs.</summary>
    public const string KeysWriteScope = "keys:write";

    /// <summary>The state of a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="now">The instant, normally <see cref="CliContext.Now"/>.</param>
    /// <returns>
    /// <see cref="Revoked"/> when <c>revoked_at</c> is set; else <see cref="Expired"/> when
    /// <c>expires_at</c> is at or before <paramref name="now"/>; else <see cref="Active"/>.
    /// </returns>
    public static string Of(ApiKeyResponse key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.RevokedAt is not null)
        {
            return Revoked;
        }

        return key.ExpiresAt is DateTimeOffset expires && expires <= now ? Expired : Active;
    }

    /// <summary>The expiry of a key as tables show it.</summary>
    /// <param name="key">The key.</param>
    /// <param name="zone">The zone the time is shown in.</param>
    /// <returns><see cref="Never"/>, or the local time such as <c>2027-03-01 12:00</c>.</returns>
    public static string ExpiresText(ApiKeyResponse key, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(zone);

        return key.ExpiresAt is DateTimeOffset expires ? DisplayFormat.Timestamp(expires, zone) : Never;
    }

    /// <summary>Whether an active key expires within a window from now.</summary>
    /// <param name="key">The key.</param>
    /// <param name="now">The instant.</param>
    /// <param name="window">The window, for example 14 days.</param>
    /// <returns>
    /// <see langword="true"/> when the key is <see cref="Active"/> and its <c>expires_at</c> is at most
    /// <paramref name="window"/> after <paramref name="now"/>; expired, revoked and never-expiring keys
    /// answer <see langword="false"/>.
    /// </returns>
    public static bool ExpiresWithin(ApiKeyResponse key, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(key);

        return string.Equals(Of(key, now), Active, StringComparison.Ordinal)
            && key.ExpiresAt is DateTimeOffset expires
            && expires <= now + window;
    }

    /// <summary>
    /// Whether a key can create and revoke API keys: it is <see cref="Active"/>, its role is
    /// <see cref="OwnerRole"/>, and its scopes are empty or hold <see cref="KeysWriteScope"/>.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="now">The instant.</param>
    /// <returns><see langword="true"/> for a key that can manage API keys.</returns>
    public static bool CanManageKeys(ApiKeyResponse key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!string.Equals(Of(key, now), Active, StringComparison.Ordinal)
            || !string.Equals((key.Role ?? string.Empty).Trim(), OwnerRole, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        IReadOnlyList<string> scopes = key.Scopes ?? [];
        return scopes.Count == 0
            || scopes.Any(scope => string.Equals((scope ?? string.Empty).Trim(), KeysWriteScope, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// When key management ends by expiry: the latest <c>expires_at</c> of the keys that
    /// <see cref="CanManageKeys"/>, when there is at least one and every one of them expires.
    /// </summary>
    /// <param name="keys">The keys of the workspace.</param>
    /// <param name="now">The instant.</param>
    /// <returns>
    /// The instant after which no key can manage API keys, or <see langword="null"/> when no key can
    /// manage them now or one of those that can never expires.
    /// </returns>
    public static DateTimeOffset? OwnerKeysExpiry(IEnumerable<ApiKeyResponse> keys, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(keys);

        DateTimeOffset? latest = null;
        foreach (ApiKeyResponse key in keys)
        {
            if (!CanManageKeys(key, now))
            {
                continue;
            }

            if (key.ExpiresAt is not DateTimeOffset expires)
            {
                return null;
            }

            if (latest is not DateTimeOffset current || expires > current)
            {
                latest = expires;
            }
        }

        return latest;
    }
}
