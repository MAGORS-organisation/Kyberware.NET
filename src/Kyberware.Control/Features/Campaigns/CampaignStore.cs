using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Kyberware.Control.Features.Shared;

using Microsoft.EntityFrameworkCore;

namespace Kyberware.Control.Features.Campaigns;

/// <summary>
/// The values of a campaign, as they are stored.
/// </summary>
/// <remarks>
/// The <c>campaigns</c> table has one JSON column, named for the UTM parameters that it was made for. All values are in
/// this column: the UTM parameters, the routing rules and the defaults of a new link.
/// </remarks>
public sealed record CampaignDocument
{
    /// <summary>UTM parameters copied into links created from this campaign.</summary>
    public IReadOnlyDictionary<string, string> Utm { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Routing rules copied into a link that supplies none of its own.</summary>
    public IReadOnlyList<RoutingRule> RoutingRules { get; init; } = [];

    /// <summary>Default web fallback target.</summary>
    public string? TargetUrl { get; init; }

    /// <summary>Default deep link path.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>Default Open Graph metadata.</summary>
    public OgMeta? Og { get; init; }

    /// <summary>Tags added to every link created from this campaign.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// Reads and writes campaigns.
/// </summary>
/// <remarks>
/// The context is used directly rather than through a repository because there is no other consumer
/// of <c>campaigns</c> in the control plane, and a repository whose only caller is one feature is a
/// layer without a boundary. The tenant query filter applies exactly as it does everywhere else, so
/// a campaign belonging to another tenant is simply not in the queryable.
/// </remarks>
public sealed class CampaignStore
{
    /// <summary>The order of the campaigns: newest first.</summary>
    public static readonly PageOrder<Campaign> Order =
        PageOrder.Descending("campaigns", (Campaign c) => c.CreatedAt, c => c.Id);

    /// <summary>
    /// The format of a value. A member that an answer would leave out is an error. A condition that this release does not know is
    /// not left out (<see cref="RuleCondition.Unknown"/>).
    /// </summary>
    private static readonly JsonSerializerOptions StrictFormat = new(KyberwareJson.Default)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly KyberwareDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The control-plane context.</param>
    public CampaignStore(KyberwareDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <summary>Lists the tenant's campaigns, newest first.</summary>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The campaigns.</returns>
    public Task<PagedResponse<Campaign>> ListAsync(PageRequest page, CancellationToken cancellationToken) =>
        _db.Campaigns.AsNoTracking().ToPageAsync(Order, page, cancellationToken);

    /// <summary>Loads one campaign.</summary>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The campaign, or <see langword="null"/>.</returns>
    public async Task<Campaign?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    /// <summary>Creates a campaign.</summary>
    /// <param name="name">Campaign name.</param>
    /// <param name="document">The values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored campaign row.</returns>
    public async Task<Campaign> CreateAsync(
        string name,
        CampaignDocument document,
        CancellationToken cancellationToken)
    {
        Campaign campaign = new()
        {
            Name = name,
            Utm = Render(document),
        };

        _db.Campaigns.Add(campaign);
        await _db.SaveChangesAsync(cancellationToken);

        return campaign;
    }

    /// <summary>Changes a campaign, as it is stored at this moment.</summary>
    /// <param name="tenantId">The tenant of the caller.</param>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="change">Changes the row. It runs again when the transaction is repeated.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored campaign row, or <see langword="null"/> when there is no such campaign.</returns>
    /// <remarks>
    /// All values are in one column. Without the lock, the later one of two changes would write back the values that the
    /// earlier one replaced.
    /// </remarks>
    public Task<Campaign?> ChangeAsync(
        Guid tenantId,
        Guid id,
        Action<Campaign> change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        return _db.InTransactionAsync(
            async token =>
            {
                Campaign? campaign = await _db.Campaigns
                    .FromSql($"SELECT * FROM campaigns WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE")
                    .FirstOrDefaultAsync(token);

                if (campaign is null)
                {
                    return null;
                }

                change(campaign);
                await _db.SaveChangesAsync(token);

                return campaign;
            },
            cancellationToken);
    }

    /// <summary>Removes a campaign.</summary>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was removed.</returns>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Campaigns.Where(c => c.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;

    /// <summary>Renders the values for the campaign column.</summary>
    /// <param name="document">The values.</param>
    /// <returns>The JSON to store.</returns>
    public static string Render(CampaignDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return JsonSerializer.Serialize(document, KyberwareJson.Default);
    }

    /// <summary>
    /// Reads a stored campaign column.
    /// </summary>
    /// <param name="json">The stored document.</param>
    /// <returns>The values, never <see langword="null"/>. The API accepts each of them in a request.</returns>
    /// <remarks>
    /// Each value is read on its own, so one that cannot be read does not hide the others. <c>1.0.0-a3</c> stored such
    /// values, for example a routing rule without its identifier. It also stored <c>null</c> in the lists, which the API
    /// refuses now.
    /// </remarks>
    public static CampaignDocument Parse(string? json)
    {
        JsonObject document = Document(json);

        return new CampaignDocument
        {
            Utm = ControlJson.WithoutNulls(Read<Dictionary<string, string>>(document["utm"])),
            RoutingRules = [.. RulesOf(document).Select(Rule).OfType<RoutingRule>()],
            TargetUrl = Text(Read<string>(document["target_url"])),
            DeeplinkPath = Text(Read<string>(document["deeplink_path"])),
            Og = Read<OgMeta>(document["og"]),
            Tags = ControlJson.WithoutNulls(Read<string[]>(document["tags"])),
        };
    }

    /// <summary>Whether this release can check each routing rule of a stored campaign column for a new short link.</summary>
    /// <param name="json">The stored document.</param>
    /// <returns>
    /// <see langword="false"/> when a rule is not in <see cref="CampaignDocument.RoutingRules"/>, or has a condition that only a
    /// later release knows.
    /// </returns>
    public static bool CanCheckRules(string? json) =>
        RulesOf(Document(json)).Select(Rule).All(static rule => rule is { When: null or { Unknown: null } });

    /// <summary>Replaces members of a stored campaign column.</summary>
    /// <param name="json">The stored document.</param>
    /// <param name="values">Has the new values.</param>
    /// <param name="members">The names of the members to replace.</param>
    /// <returns>The JSON to store.</returns>
    /// <remarks>
    /// Each other member stays as it is stored, also when this release cannot read it. So a change of the tags does not
    /// remove a routing rule that nobody sees, and not a member that a later release added. With a new target and without new
    /// rules, only the URL of a default rule that goes to the old target changes too, as for a short link.
    /// </remarks>
    public static string Replace(string? json, CampaignDocument values, IReadOnlyCollection<string> members)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(members);

        JsonObject document = Document(json);
        string? previousTarget = Text(Read<string>(document["target_url"]));
        JsonObject given = JsonSerializer.SerializeToNode(values, KyberwareJson.Default)!.AsObject();

        foreach (string member in members)
        {
            _ = document.Remove(member);

            if (given.TryGetPropertyValue(member, out JsonNode? value))
            {
                document.Add(member, value?.DeepClone());
            }
        }

        if (previousTarget is not null
            && values.TargetUrl is { } target
            && members.Contains("target_url")
            && !members.Contains("routing_rules"))
        {
            foreach (JsonNode rule in RulesOf(document).Where(rule => Read<RoutingRule>(rule)?.FollowsTarget(previousTarget) == true))
            {
                rule["then"]!["url"] = target;
            }
        }

        // Up to 1.0.0-a3, a document without this member was read as a flat map.
        _ = document.TryAdd("utm", new JsonObject());

        return document.ToJsonString();
    }

    /// <summary>The routing rules of a stored campaign column, for a copy of the data of the tenant.</summary>
    /// <param name="json">The stored document.</param>
    /// <returns>
    /// The rules in the form of the API. When one of them cannot be read, all of them are as they are stored: without it, the
    /// owner would not know that there was a rule.
    /// </returns>
    public static string RulesForExport(string? json)
    {
        JsonNode[] stored = [.. RulesOf(Document(json))];
        JsonArray asStored = [.. stored.Select(static rule => rule.DeepClone())];
        RoutingRule[] rules = [.. stored.Select(Rule).OfType<RoutingRule>()];

        return rules.Length == stored.Length
            ? JsonSerializer.Serialize(rules, KyberwareJson.Default)
            : asStored.ToJsonString();
    }

    /// <summary>
    /// A member of a stored campaign column that an answer cannot show, or only in part, for a copy of the data of the tenant.
    /// </summary>
    /// <typeparam name="T">The type of the member.</typeparam>
    /// <param name="json">The stored document.</param>
    /// <param name="member">The name of the member.</param>
    /// <returns>The member as it is stored, or <see langword="null"/> when an answer has all of it.</returns>
    public static string? Unreadable<T>(string? json, string member)
        where T : class =>
        Document(json)[member] is { } stored && Read<T>(stored, StrictFormat) is null ? stored.ToJsonString() : null;

    /// <summary>A text of a campaign: without white space at its ends, and absent when nothing is left.</summary>
    /// <param name="value">The text, or <see langword="null"/>.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    internal static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The stored document. It is empty when the column has something else.</summary>
    /// <remarks>
    /// A row written by an older version holds a flat string map of UTM parameters and nothing else. It is read as a campaign
    /// with those UTM parameters and no rules, rather than as a parse failure: the column changed shape, the data did not
    /// become wrong. A document can have only texts too, because <c>1.0.0-a3</c> stored nothing for <c>null</c> in place of a
    /// list. It then has a target or a deep link path, and no map of UTM parameters has these names.
    /// </remarks>
    private static JsonObject Document(string? json)
    {
        JsonObject? stored;

        try
        {
            stored = string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            stored = null;
        }

        bool isFlatMap = stored is { Count: > 0 }
            && !stored.ContainsKey("target_url")
            && !stored.ContainsKey("deeplink_path")
            && stored.All(static member => member.Value is null || member.Value.GetValueKind() == JsonValueKind.String);

        return isFlatMap ? new JsonObject { ["utm"] = stored } : stored ?? [];
    }

    /// <summary>The items of the stored rule set that are not <c>null</c>.</summary>
    private static IEnumerable<JsonNode> RulesOf(JsonObject document) => (document["routing_rules"] as JsonArray ?? []).OfType<JsonNode>();

    /// <summary>Reads one routing rule, and leaves out each <c>null</c> in the lists of its condition.</summary>
    /// <param name="stored">The rule. It is changed.</param>
    /// <returns>
    /// The rule, or <see langword="null"/> when it cannot be read. This is also the case when a list has nothing but
    /// <c>null</c>: an empty list is no condition, so the rule would match clients that it never matched.
    /// </returns>
    private static RoutingRule? Rule(JsonNode stored)
    {
        foreach (JsonArray list in ((stored as JsonObject)?["when"] as JsonObject ?? []).Select(static member => member.Value).OfType<JsonArray>())
        {
            if (list.RemoveAll(static item => item is null) > 0 && list.Count == 0)
            {
                return null;
            }
        }

        return Read<RoutingRule>(stored, StrictFormat);
    }

    private static T? Read<T>(JsonNode? value, JsonSerializerOptions? options = null)
        where T : class
    {
        try
        {
            return value.Deserialize<T>(options ?? KyberwareJson.Default);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
