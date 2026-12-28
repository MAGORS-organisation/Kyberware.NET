using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Abuse;

namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Reads and writes the <c>jsonb</c> columns that hold shared domain shapes.
/// </summary>
/// <remarks>
/// <para>
/// Everything here goes through <see cref="KyberwareDomainJsonContext"/>, the same source-generated
/// metadata the persistence layer and the edge read those columns with. That is not a style
/// preference: it is the only way the control plane can guarantee a stored document round trips.
/// If the API wrote a rule set through one serializer configuration and the edge read it through
/// another, a difference in enumeration spelling would turn a stored <c>app_or_store</c> action
/// into an unreadable one, and the edge answers an unreadable rule set with 404.
/// </para>
/// <para>
/// The HTTP wire format is a separate question and is configured once in
/// <c>AddKyberwareControlCore</c>. A value therefore crosses two boundaries — request JSON to object,
/// object to column JSON — and each boundary is owned by exactly one configuration.
/// </para>
/// </remarks>
internal static class ControlJson
{
    /// <summary>An empty JSON object, the default of every document column.</summary>
    internal const string EmptyObject = "{}";

    /// <summary>An empty JSON array, the default of the routing rule column.</summary>
    internal const string EmptyArray = "[]";

    /// <summary>The most UTM parameters of a short link or a campaign.</summary>
    internal const int MaxUtmParameters = 32;

    /// <summary>The most characters of the name of a UTM parameter, and of its value.</summary>
    internal const int MaxUtmLength = 255;

    private const string NotNull = "The value cannot be null. Leave it out.";

    /// <summary>
    /// Reads the stored documents, and refuses a member that an answer would leave out. The other readers ignore such a member,
    /// because the edge node does it too. A condition that this release does not know is in each answer
    /// (<see cref="RuleCondition.Unknown"/>), so it is not refused here.
    /// </summary>
    private static readonly KyberwareDomainJsonContext KnownMembers = new(
        new JsonSerializerOptions(KyberwareDomainJsonContext.Default.Options)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        });

    /// <summary>Renders a rule set for the <c>links.routing_rules</c> column.</summary>
    /// <param name="rules">The rules, in evaluation order.</param>
    /// <returns>The document to store.</returns>
    internal static string WriteRoutingRules(IReadOnlyList<RoutingRule>? rules)
    {
        if (rules is null || rules.Count == 0)
        {
            return EmptyArray;
        }

        RoutingRule[] array = rules as RoutingRule[] ?? [.. rules];

        return JsonSerializer.Serialize(array, KyberwareDomainJsonContext.Default.RoutingRuleArray);
    }

    /// <summary>Reads a rule set, treating a malformed document as no rules.</summary>
    /// <param name="json">The stored document.</param>
    /// <returns>The rules, never <see langword="null"/>.</returns>
    /// <remarks>
    /// A rule set that will not parse must not route anything, so the caller sees an empty set
    /// rather than a guess. The routing engine answers an empty set with
    /// <see cref="DecisionKind.NotFound"/>, which is the fail-closed outcome.
    /// </remarks>
    internal static IReadOnlyList<RoutingRule> ReadRoutingRules(string? json) =>
        TryRead(json, KyberwareDomainJsonContext.Default.RoutingRuleArray, out RoutingRule[]? rules) ? rules : [];

    /// <summary>Whether this release can read each value in the stored rule set of a link.</summary>
    /// <param name="link">The link.</param>
    /// <returns><see langword="false"/> for example when a rule has an action that only a later release knows.</returns>
    internal static bool CanReadRoutingRules(Link link) => TryRead(link.RoutingRules, KnownMembers.RoutingRuleArray, out _);

    /// <summary>Whether this release can read each value in the documents of a stored link.</summary>
    /// <param name="link">The link, as it is or as one of its versions stored it.</param>
    /// <returns><see langword="false"/> when an answer would leave out a stored value.</returns>
    /// <remarks>
    /// The routing engine goes on without this value. But a client that sends such an answer back removes what is stored, for
    /// example the rule that blocks a country.
    /// </remarks>
    internal static bool CanRead(Link link) =>
        CanReadRoutingRules(link)
        && TryRead(link.OgMeta, KnownMembers.OgMeta, out _)
        && CanReadUtm(link);

    /// <summary>Whether this release can read the stored UTM parameters of a link.</summary>
    /// <param name="link">The link.</param>
    /// <returns><see langword="false"/> for example when a parameter has a number as its value.</returns>
    internal static bool CanReadUtm(Link link) => TryRead(link.Utm, KnownMembers.DictionaryStringString, out _);

    /// <summary>Renders Open Graph metadata for the <c>links.og_meta</c> column.</summary>
    /// <param name="og">The metadata, or <see langword="null"/>.</param>
    /// <returns>The document to store.</returns>
    internal static string WriteOgMeta(OgMeta? og) =>
        og is null
            ? EmptyObject
            : JsonSerializer.Serialize(og, KyberwareDomainJsonContext.Default.OgMeta);

    /// <summary>
    /// Validates Open Graph metadata before persisting it to a link, domain, or campaign.
    /// </summary>
    /// <param name="og">Metadata supplied on write, or <see langword="null"/>.</param>
    /// <param name="member">The name of the metadata in the request: <c>og</c> or <c>default_og</c>.</param>
    /// <param name="errors">The errors of the request. Each value that a preview page cannot have adds one.</param>
    internal static void ValidateOgMeta(OgMeta? og, string member, Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (og is null)
        {
            return;
        }

        TextLimit.Check(og.Title, OgMeta.MaxTextLength, member + ".title", errors);
        TextLimit.Check(og.Description, OgMeta.MaxTextLength, member + ".description", errors);
        TextLimit.Check(og.SiteName, OgMeta.MaxTextLength, member + ".site_name", errors);
        TextLimit.Check(og.Type, OgMeta.MaxTextLength, member + ".type", errors);
        TextLimit.Check(og.TwitterCard, OgMeta.MaxTextLength, member + ".twitter_card", errors);

        // White space alone is the same as no image, but it is stored too.
        TextLimit.Check(og.ImageUrl, TargetUrlPolicy.MaxUrlLength, member + ".image_url", errors);

        if (!string.IsNullOrWhiteSpace(og.ImageUrl)
            && TargetUrlPolicy.ValidateSyntax(og.ImageUrl) is { Level: not UrlSafetyLevel.Safe } verdict)
        {
            errors[member + ".image_url"] =
                [verdict.Reason ?? "The Open Graph image URL must be an absolute public http or https URL."];
        }
    }

    /// <summary>Limits the UTM parameters of a request, and names each one whose value is <c>null</c>.</summary>
    /// <param name="utm">The parameters, or <see langword="null"/>.</param>
    /// <param name="errors">The errors of the request. A parameter that is too long or has no value adds one.</param>
    /// <remarks>
    /// Only the compiler knows that the values of the map cannot be <see langword="null"/>. The JSON reader accepts it, and an
    /// answer would then have a member without a value.
    /// </remarks>
    internal static void ValidateUtm(IReadOnlyDictionary<string, string>? utm, Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (utm?.Count > MaxUtmParameters)
        {
            errors["utm"] = [string.Create(CultureInfo.InvariantCulture, $"There can be at most {MaxUtmParameters} UTM parameters.")];

            return;
        }

        foreach ((string name, string? value) in utm ?? ReadOnlyDictionary<string, string>.Empty)
        {
            if (name.Length > MaxUtmLength)
            {
                // The error does not have the name, because then it would be as long as the request.
                errors["utm"] =
                    [string.Create(CultureInfo.InvariantCulture, $"The name of a UTM parameter can have at most {MaxUtmLength} characters.")];
            }
            else if (value is null)
            {
                errors["utm." + name] = [NotNull];
            }
            else
            {
                TextLimit.Check(value, MaxUtmLength, "utm." + name, errors);
            }
        }
    }

    /// <summary>Names the values of a document that are <c>null</c>, although the contract permits no <c>null</c> there.</summary>
    /// <typeparam name="T">The type of the document.</typeparam>
    /// <param name="document">What the request would store.</param>
    /// <param name="errors">
    /// The errors of the request. Each <c>null</c> in a list or in a map adds one, and so does the first required member
    /// that is <c>null</c>.
    /// </param>
    /// <remarks>
    /// The JSON reader accepts such a value, because only the compiler knows better. The wire format then omits a member
    /// without a value. Thus a <c>null</c> that is still there is in a list or in a map, and each answer would have it. And
    /// nobody could read an object again that is stored without a required member, for example a routing rule.
    /// </remarks>
    internal static void ValidateNulls<T>(T document, Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        JsonNode? stored = JsonSerializer.SerializeToNode(document, KyberwareJson.Default);
        Visit(stored, string.Empty);

        try
        {
            _ = stored.Deserialize<T>(KyberwareJson.Default);
        }
        catch (JsonException exception)
        {
            BodyErrors.Add(errors, exception);
        }

        void Visit(JsonNode? node, string path)
        {
            switch (node)
            {
                case null:
                    errors[path] = [NotNull];
                    break;

                case JsonArray items:
                    for (int i = 0; i < items.Count; i++)
                    {
                        Visit(items[i], string.Create(CultureInfo.InvariantCulture, $"{path}[{i}]"));
                    }

                    break;

                case JsonObject members:
                    foreach ((string name, JsonNode? value) in members)
                    {
                        Visit(value, path.Length == 0 ? name : path + "." + name);
                    }

                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>Reads Open Graph metadata, treating a malformed document as none.</summary>
    /// <param name="json">The stored document.</param>
    /// <returns>The metadata, never <see langword="null"/>.</returns>
    internal static OgMeta ReadOgMeta(string? json) =>
        TryRead(json, KyberwareDomainJsonContext.Default.OgMeta, out OgMeta? og) ? og : OgMeta.Empty;

    /// <summary>Renders a flat string map, such as the UTM defaults of a link.</summary>
    /// <param name="map">The entries, or <see langword="null"/>.</param>
    /// <returns>The document to store.</returns>
    /// <remarks>
    /// Dictionary keys keep their spelling. UTM parameters are data rather than identifiers, and
    /// renaming <c>utm_Source</c> to <c>utm_source</c> on the way in would silently change what the
    /// customer's analytics receives.
    /// </remarks>
    internal static string WriteStringMap(IReadOnlyDictionary<string, string>? map)
    {
        if (map is null || map.Count == 0)
        {
            return EmptyObject;
        }

        Dictionary<string, string> materialized = map as Dictionary<string, string>
            ?? new Dictionary<string, string>(map, StringComparer.Ordinal);

        return JsonSerializer.Serialize(
            materialized,
            KyberwareDomainJsonContext.Default.DictionaryStringString);
    }

    /// <summary>Reads a flat string map, treating a malformed document as empty.</summary>
    /// <param name="json">The stored document.</param>
    /// <returns>The entries, never <see langword="null"/>.</returns>
    internal static IReadOnlyDictionary<string, string> ReadStringMap(string? json) =>
        WithoutNulls(TryRead(json, KyberwareDomainJsonContext.Default.DictionaryStringString, out Dictionary<string, string>? map) ? map : null);

    /// <summary>The entries of a stored map that have a value.</summary>
    /// <param name="map">The entries, or <see langword="null"/>.</param>
    /// <returns>The entries, never <see langword="null"/>.</returns>
    /// <remarks>
    /// <c>1.0.0-a3</c> stored a UTM parameter without a value, which <see cref="ValidateUtm"/> refuses now. An answer omits it.
    /// </remarks>
    internal static Dictionary<string, string> WithoutNulls(IReadOnlyDictionary<string, string>? map) =>
        (map ?? ReadOnlyDictionary<string, string>.Empty)
            .Where(static entry => entry.Value is not null)
            .ToDictionary(StringComparer.Ordinal);

    /// <summary>The items of a stored list that are not <c>null</c>, which <see cref="ValidateNulls"/> refuses now.</summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="list">The items, or <see langword="null"/>.</param>
    /// <returns>The items, never <see langword="null"/>.</returns>
    internal static IReadOnlyList<T> WithoutNulls<T>(IReadOnlyList<T>? list)
        where T : class =>
        [.. (list ?? []).Where(static item => item is not null)];

    /// <summary>Reads a stored document.</summary>
    /// <returns><see langword="false"/> when there is none, or when it does not have the form of the type.</returns>
    private static bool TryRead<T>(string? json, JsonTypeInfo<T> type, [NotNullWhen(true)] out T? value)
        where T : class
    {
        try
        {
            value = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize(json, type);
        }
        catch (JsonException)
        {
            value = null;
        }

        return value is not null;
    }
}
