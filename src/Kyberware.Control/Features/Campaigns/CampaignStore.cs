using System.Text.Json;
using System.Text.Json.Nodes;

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

    /// <summary>The member that each stored document has. A document without it is a bare map of UTM parameters.</summary>
    private const string DocumentMarker = "utm";

    /// <summary>The member with the routing rules.</summary>
    private const string RulesMember = "routing_rules";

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
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (campaign is null)
        {
            return false;
        }

        _db.Campaigns.Remove(campaign);
        await _db.SaveChangesAsync(cancellationToken);

        return true;
    }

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
    /// <returns>The values, never <see langword="null"/>.</returns>
    /// <remarks>
    /// A row written by an older version holds a flat string map of UTM parameters and nothing else.
    /// It is read as a campaign with those UTM parameters and no rules, rather than as a parse failure:
    /// the column changed shape, the data did not become wrong.
    /// </remarks>
    public static CampaignDocument Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new CampaignDocument();
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new CampaignDocument();
            }

            if (!document.RootElement.TryGetProperty(DocumentMarker, out JsonElement utm)
                || utm.ValueKind != JsonValueKind.Object)
            {
                return new CampaignDocument
                {
                    Utm = ControlJson.ReadStringMap(json),
                };
            }

            CampaignDocument stored = Read(document.RootElement);

            return stored with
            {
                Utm = ControlJson.WithoutNulls(stored.Utm),
                RoutingRules = ControlJson.WithoutNulls(stored.RoutingRules),
                Tags = ControlJson.WithoutNulls(stored.Tags),
            };
        }
        catch (JsonException)
        {
            return new CampaignDocument();
        }
    }

    /// <summary>Reads a document, and leaves out each routing rule that cannot be read.</summary>
    /// <param name="document">The stored document.</param>
    /// <returns>The values.</returns>
    /// <exception cref="JsonException">A different value cannot be read.</exception>
    /// <remarks>
    /// <c>1.0.0-a3</c> stored a rule also without its identifier or its action. One such rule must not hide the other values
    /// of the campaign: a <c>PATCH</c> would then write the document without them.
    /// </remarks>
    private static CampaignDocument Read(JsonElement document)
    {
        try
        {
            return document.Deserialize<CampaignDocument>(KyberwareJson.Default) ?? new CampaignDocument();
        }
        catch (JsonException) when (document.TryGetProperty(RulesMember, out JsonElement rules)
            && rules.ValueKind == JsonValueKind.Array)
        {
            JsonObject readable = JsonObject.Create(document)!;
            readable[RulesMember] = new JsonArray(
                [.. rules.EnumerateArray().Where(IsRule).Select(static rule => (JsonNode?)JsonObject.Create(rule))]);

            return readable.Deserialize<CampaignDocument>(KyberwareJson.Default) ?? new CampaignDocument();
        }
    }

    private static bool IsRule(JsonElement value)
    {
        try
        {
            return value.Deserialize<RoutingRule>(KyberwareJson.Default) is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
