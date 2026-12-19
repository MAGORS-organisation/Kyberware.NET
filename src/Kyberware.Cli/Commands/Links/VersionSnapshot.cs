using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links;

/// <summary>
/// The values of a link at one version, read from the <c>snapshot</c> of
/// <c>GET /api/v1/links/{id}/versions</c>, for <c>kyberware links versions &lt;link&gt; --version &lt;n&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// The snapshot is the server's stored link document, not a <c>LinkResponse</c>: its id is a number,
/// <c>routing_rules</c> and <c>utm</c> are strings that hold JSON, and its timestamps may be stale.
/// Every member is read on its own, so a member that is missing or cannot be read shows as absent and
/// spoils nothing else.
/// </para>
/// <para>
/// The enum values inside the stored rules may be spelled the API's way (<c>app_or_store</c>) or the
/// .NET way (<c>AppOrStore</c>); both are read.
/// </para>
/// </remarks>
internal sealed record VersionSnapshot
{
    /// <summary>The title, or <see langword="null"/>.</summary>
    public string? Title { get; init; }

    /// <summary>The target URL, or <see langword="null"/>.</summary>
    public string? TargetUrl { get; init; }

    /// <summary>The deep link path, or <see langword="null"/>.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>The tags; empty when there are none or they cannot be read.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The UTM parameters, or <see langword="null"/> when they cannot be read.</summary>
    public IReadOnlyDictionary<string, string>? Utm { get; init; }

    /// <summary>Whether the link was switched on, or <see langword="null"/> when unknown.</summary>
    public bool? IsActive { get; init; }

    /// <summary>When the link started to answer, or <see langword="null"/>.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>When the link stopped answering, or <see langword="null"/>.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Where the expired link redirected, or <see langword="null"/>.</summary>
    public string? ExpiredUrl { get; init; }

    /// <summary>The routing rules, or <see langword="null"/> when they cannot be read.</summary>
    public IReadOnlyList<RoutingRule>? Rules { get; init; }

    /// <summary>Reads a stored link document.</summary>
    /// <param name="snapshot">The <c>snapshot</c> member of a version, as the server returned it.</param>
    /// <returns>The values; a snapshot that is not an object gives one with every value absent.</returns>
    public static VersionSnapshot Read(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object)
        {
            return new VersionSnapshot();
        }

        return new VersionSnapshot
        {
            Title = ReadString(snapshot, "title"),
            TargetUrl = ReadString(snapshot, "target_url"),
            DeeplinkPath = ReadString(snapshot, "deeplink_path"),
            Tags = ReadStrings(snapshot, "tags"),
            Utm = ReadUtm(snapshot),
            IsActive = ReadBoolean(snapshot, "is_active"),
            StartsAt = ReadInstant(snapshot, "starts_at"),
            ExpiresAt = ReadInstant(snapshot, "expires_at"),
            ExpiredUrl = ReadString(snapshot, "expired_url"),
            Rules = ReadRules(snapshot),
        };
    }

    /// <summary>A string member.</summary>
    /// <param name="document">The snapshot.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The value, or <see langword="null"/> when it is missing or not a string.</returns>
    private static string? ReadString(JsonElement document, string name) =>
        document.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A Boolean member.</summary>
    /// <param name="document">The snapshot.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The value, or <see langword="null"/> when it is missing or not a Boolean.</returns>
    private static bool? ReadBoolean(JsonElement document, string name) =>
        document.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    /// <summary>A timestamp member.</summary>
    /// <param name="document">The snapshot.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The instant, or <see langword="null"/> when it is missing or not a timestamp.</returns>
    private static DateTimeOffset? ReadInstant(JsonElement document, string name) =>
        document.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.TryGetDateTimeOffset(out DateTimeOffset instant)
            ? instant
            : null;

    /// <summary>A member that is a list of strings.</summary>
    /// <param name="document">The snapshot.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The strings in order; other items are skipped, a missing member gives none.</returns>
    private static string[] ReadStrings(JsonElement document, string name)
    {
        if (!document.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<string> strings = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
            {
                strings.Add(text);
            }
        }

        return [.. strings];
    }

    /// <summary>The <c>utm</c> member: a string that holds a JSON object, or an object.</summary>
    /// <param name="document">The snapshot.</param>
    /// <returns>The parameters, or <see langword="null"/> when they are missing or cannot be read.</returns>
    private static Dictionary<string, string>? ReadUtm(JsonElement document)
    {
        if (!document.TryGetProperty("utm", out JsonElement value))
        {
            return null;
        }

        try
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(value.GetString() ?? string.Empty, KyberwareJson.Default);
            }

            return value.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(value, KyberwareJson.Default)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The <c>routing_rules</c> member: a string that holds a JSON array, or an array.</summary>
    /// <param name="document">The snapshot.</param>
    /// <returns>The rules, or <see langword="null"/> when they are missing or cannot be read.</returns>
    private static RoutingRule[]? ReadRules(JsonElement document)
    {
        if (!document.TryGetProperty("routing_rules", out JsonElement value))
        {
            return null;
        }

        try
        {
            JsonNode? node = value.ValueKind switch
            {
                JsonValueKind.String => JsonNode.Parse(value.GetString() ?? string.Empty),
                JsonValueKind.Array => JsonNode.Parse(value.GetRawText()),
                _ => null,
            };

            if (node is not JsonArray rules || rules.Any(rule => rule is not JsonObject))
            {
                return null;
            }

            foreach (JsonNode? rule in rules)
            {
                if (rule is JsonObject ruleObject && ruleObject["then"] is JsonObject then)
                {
                    NormalizeEnum(then, "action");
                    NormalizeEnum(then, "interstitial");
                }
            }

            return JsonSerializer.Deserialize<RoutingRule[]>(rules, KyberwareJson.Default);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Rewrites an enum value spelled the .NET way (<c>AppOrStore</c>) the API's way (<c>app_or_store</c>).</summary>
    /// <param name="then">The <c>then</c> object of a rule.</param>
    /// <param name="name">The member that holds the enum value.</param>
    private static void NormalizeEnum(JsonObject then, string name)
    {
        if (then[name] is JsonValue value && value.TryGetValue(out string? text) && text.Any(char.IsUpper))
        {
            then[name] = JsonNamingPolicy.SnakeCaseLower.ConvertName(text);
        }
    }
}
