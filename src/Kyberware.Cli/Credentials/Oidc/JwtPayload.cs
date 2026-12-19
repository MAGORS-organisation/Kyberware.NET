using System.Buffers.Text;
using System.Text.Json;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Reads the payload of a JSON Web Token (an access or ID token) for display and checks, without verifying its
/// signature: the server verifies access tokens, and an ID token comes straight from the token endpoint over TLS.
/// </summary>
internal static class JwtPayload
{
    /// <summary>The largest payload read, decoded, in bytes.</summary>
    public const int MaxPayloadBytes = 64 * 1024;

    /// <summary>The roles of a workspace, lowest first.</summary>
    private static readonly string[] Roles = ["viewer", "editor", "admin", "owner"];

    /// <summary>The claims that may name the account, in the order they are tried.</summary>
    private static readonly string[] AccountClaims = ["email", "preferred_username", "name", "upn", "sub"];

    /// <summary>
    /// Whether a token has the shape of a signed JWT: exactly three base64url segments separated by dots, the first
    /// two not empty, and a payload that is a JSON object. A JWE (five segments) or an opaque token is not.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <returns><see langword="true"/> for a JWT.</returns>
    public static bool LooksLikeJwt(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        string[] segments = token.Split('.');
        return segments.Length == 3
            && segments[0].Length > 0
            && segments[1].Length > 0
            && IsBase64Url(segments[0])
            && IsBase64Url(segments[2])
            && TryRead(token, out _);
    }

    /// <summary>Reads the payload of a token.</summary>
    /// <param name="token">The token.</param>
    /// <param name="payload">The payload, a JSON object of at most 64 KiB once decoded.</param>
    /// <returns><see langword="true"/> when the token has three segments and its payload is such an object.</returns>
    public static bool TryRead(string token, out JsonElement payload)
    {
        ArgumentNullException.ThrowIfNull(token);

        payload = default;
        string[] segments = token.Split('.');
        if (segments.Length != 3 || segments[1].Length == 0 || !IsBase64Url(segments[1]))
        {
            return false;
        }

        string encoded = segments[1].TrimEnd('=');
        if (Base64Url.GetMaxDecodedLength(encoded.Length) > MaxPayloadBytes)
        {
            return false;
        }

        try
        {
            byte[] decoded = Base64Url.DecodeFromChars(encoded);
            JsonElement element = JsonElement.Parse(decoded.AsSpan(), OidcJson.DocumentOptions);
            if (!OidcJson.IsObject(element))
            {
                return false;
            }

            payload = element;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }

    /// <summary>The audiences of a payload: its <c>aud</c>, a string or an array of strings.</summary>
    /// <param name="payload">The payload.</param>
    /// <returns>The audiences; empty when there is none.</returns>
    public static IReadOnlyList<string> Audiences(JsonElement payload)
    {
        if (OidcJson.String(payload, "aud") is { } single)
        {
            return [single];
        }

        return OidcJson.Strings(payload, "aud") ?? [];
    }

    /// <summary>
    /// The account a payload names, for display: the first non-empty string of <c>email</c>,
    /// <c>preferred_username</c>, <c>name</c>, <c>upn</c> and <c>sub</c>, trimmed, with its control characters
    /// replaced and at most 200 characters long.
    /// </summary>
    /// <param name="payload">The payload of an ID or access token.</param>
    /// <returns>The account, or <see langword="null"/>.</returns>
    public static string? Account(JsonElement payload)
    {
        foreach (string claim in AccountClaims)
        {
            if (OidcJson.String(payload, claim) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                return OidcText.Shown(value.Trim());
            }
        }

        return null;
    }

    /// <summary>
    /// The role a payload carries in the server's default role claim, <c>kyberware_role</c> (a string or an array of
    /// strings): the highest of <c>owner</c>, <c>admin</c>, <c>editor</c> and <c>viewer</c>, compared trimmed and
    /// ignoring case.
    /// </summary>
    /// <param name="payload">The payload of the access token.</param>
    /// <returns>The role in lower case, or <see langword="null"/> when the claim names no known role.</returns>
    public static string? Role(JsonElement payload)
    {
        List<string> values = [];
        if (OidcJson.String(payload, OidcConstants.DefaultRoleClaim) is { } single)
        {
            values.Add(single);
        }
        else if (OidcJson.Strings(payload, OidcConstants.DefaultRoleClaim) is { } many)
        {
            values.AddRange(many);
        }

        int highest = -1;
        foreach (string value in values)
        {
            int rank = Array.FindIndex(Roles, role => string.Equals(role, value.Trim(), StringComparison.OrdinalIgnoreCase));
            highest = Math.Max(highest, rank);
        }

        return highest < 0 ? null : Roles[highest];
    }

    /// <summary>Whether a segment holds only base64url characters, with at most two <c>=</c> of padding at its end.</summary>
    /// <param name="segment">The segment.</param>
    /// <returns><see langword="true"/> for a base64url segment (an empty one included).</returns>
    private static bool IsBase64Url(string segment)
    {
        string body = segment.TrimEnd('=');
        if (segment.Length - body.Length > 2)
        {
            return false;
        }

        foreach (char c in body)
        {
            if (c is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
