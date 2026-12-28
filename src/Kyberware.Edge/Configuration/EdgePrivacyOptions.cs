using System.ComponentModel.DataAnnotations;

namespace Kyberware.Edge.Configuration;

/// <summary>
/// How much of a client address the click stream is allowed to carry, bound from <c>Kyberware:Privacy</c>.
/// </summary>
/// <remarks>
/// <para>
/// This is the deployment-wide ceiling and the consent gate is the per-request one; the edge applies
/// the stricter of the two. A tenant that has full consent still stores no hash and no prefix when the
/// operator configured <see cref="IpStorageModes.None"/>, and an operator who allows a prefix still stores
/// none for a visitor who did not consent to attribution. Neither is allowed to widen the other.
/// </para>
/// <para>
/// The country and the region of a click come from the address too, through the GeoIP database. This setting
/// does not remove them, because the reports by country need them. Only the consent mode <c>off</c> does.
/// </para>
/// <para>
/// A raw address is never stored regardless of the setting: <see cref="ClickEvent"/> has no column
/// for one, so <see cref="IpStorageModes.Full"/> means the same as
/// <see cref="IpStorageModes.Prefix"/> here. It is accepted only so that a configuration written against
/// the full value set (<c>none</c>, <c>hash_only</c>, <c>prefix</c>, <c>full</c>) still passes validation.
/// </para>
/// </remarks>
public sealed class EdgePrivacyOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Privacy";

    /// <summary>
    /// One of <c>none</c>, <c>hash_only</c>, <c>prefix</c> or <c>full</c>.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    [RegularExpression("^(none|hash_only|prefix|full)$")]
    public string IpStorage { get; set; } = IpStorageModes.HashOnly;

    /// <summary>Whether a keyed hash of the address may be written.</summary>
    public bool AllowsIpHash => !string.Equals(IpStorage, IpStorageModes.None, StringComparison.Ordinal);

    /// <summary>Whether the network prefix of the address may be written.</summary>
    public bool AllowsIpPrefix =>
        string.Equals(IpStorage, IpStorageModes.Prefix, StringComparison.Ordinal) ||
        string.Equals(IpStorage, IpStorageModes.Full, StringComparison.Ordinal);
}

/// <summary>Permitted values of <see cref="EdgePrivacyOptions.IpStorage"/>.</summary>
public static class IpStorageModes
{
    /// <summary>No hash and no network prefix of the client address is written. The country and the region still are.</summary>
    public const string None = "none";

    /// <summary>The daily-rotated keyed hash of the client address is written, and no network prefix.</summary>
    public const string HashOnly = "hash_only";

    /// <summary>The keyed hash and the /24 or /48 network prefix are written.</summary>
    public const string Prefix = "prefix";

    /// <summary>
    /// Same effect as <see cref="Prefix"/>: the click stream has no column for a raw address.
    /// </summary>
    public const string Full = "full";
}
