using System.Globalization;
using System.Text.Json;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Reads members of the identity provider's JSON documents without trusting their shape: a member of another type
/// than expected counts as absent.
/// </summary>
internal static class OidcJson
{
    /// <summary>The options of every document read from the identity provider: at most 32 levels deep.</summary>
    public static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 32 };

    /// <summary>A string member.</summary>
    /// <param name="document">The document; anything but an object has no members.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The string, or <see langword="null"/> when the member is absent or not a string.</returns>
    public static string? String(JsonElement document, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return document.ValueKind == JsonValueKind.Object
            && document.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>A member that is an array of strings; other elements of the array are skipped.</summary>
    /// <param name="document">The document.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The strings, or <see langword="null"/> when the member is absent or not an array.</returns>
    public static IReadOnlyList<string>? Strings(JsonElement document, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (document.ValueKind != JsonValueKind.Object
            || !document.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<string> strings = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
            {
                strings.Add(text);
            }
        }

        return strings;
    }

    /// <summary>A member that is <see langword="true"/>.</summary>
    /// <param name="document">The document.</param>
    /// <param name="name">The member name.</param>
    /// <returns><see langword="true"/> only for the JSON value <c>true</c>.</returns>
    public static bool IsTrue(JsonElement document, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return document.ValueKind == JsonValueKind.Object
            && document.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// A whole number of seconds: a JSON number (a fraction is cut off) or a string of decimal digits, as identity
    /// providers send <c>expires_in</c> and <c>interval</c> either way.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The number, or <see langword="null"/> when the member is absent or not a number.</returns>
    public static long? Number(JsonElement document, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (document.ValueKind != JsonValueKind.Object || !document.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out long whole))
            {
                return whole;
            }

            return value.TryGetDouble(out double fraction) && double.IsFinite(fraction) && Math.Abs(fraction) < long.MaxValue
                ? (long)Math.Truncate(fraction)
                : null;
        }

        return value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : null;
    }

    /// <summary>Whether an element is a JSON object.</summary>
    /// <param name="element">The element.</param>
    /// <returns><see langword="true"/> for an object.</returns>
    public static bool IsObject(JsonElement element) => element.ValueKind == JsonValueKind.Object;
}
