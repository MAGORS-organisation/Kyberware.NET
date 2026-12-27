namespace Kyberware.Domain.Entities;

/// <summary>
/// A campaign that groups links and supplies the default values of a new link. Maps to
/// <c>campaigns</c>.
/// </summary>
public class Campaign
{
    /// <summary>Primary key, a UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>Owning tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Campaign name as shown in reports.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The default values for links of the campaign, stored as one JSON document. The name is from the UTM parameters, which
    /// were its first content.
    /// </summary>
    public string Utm { get; set; } = "{}";

    /// <summary>Creation instant, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
