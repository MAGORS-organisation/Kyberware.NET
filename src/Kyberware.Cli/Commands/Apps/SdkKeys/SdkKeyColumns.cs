using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>The columns of the SDK key commands.</summary>
internal static class SdkKeyColumns
{
    /// <summary>The status of a key that still authenticates.</summary>
    public const string Active = "active";

    /// <summary>The status of a revoked key.</summary>
    public const string Revoked = "revoked";

    /// <summary>
    /// The CSV columns of <c>kyberware apps sdk-keys list</c>: <c>id,app_id,prefix,active,created_at</c>,
    /// with <c>active</c> <c>true</c> or <c>false</c> and the creation instant in ISO 8601.
    /// </summary>
    public static IReadOnlyList<Column<SdkKeyResponse>> Csv { get; } =
    [
        new("id", key => FormatId(key.Id)),
        new("app_id", key => FormatId(key.AppId)),
        new("prefix", key => key.Prefix),
        new("active", key => key.IsActive ? "true" : "false"),
        new("created_at", key => DisplayFormat.Iso(key.CreatedAt)),
    ];

    /// <summary>
    /// The CSV columns of <c>kyberware apps sdk-keys create</c>: <c>id,app_id,prefix,created_at,secret</c>.
    /// The secret is in the document only, once, and literal: it is copied exactly, never neutralized.
    /// </summary>
    public static IReadOnlyList<Column<SdkKeyCreatedResponse>> CreatedCsv { get; } =
    [
        new("id", key => FormatId(key.Id)),
        new("app_id", key => FormatId(key.AppId)),
        new("prefix", key => key.Prefix),
        new("created_at", key => DisplayFormat.Iso(key.CreatedAt)),
        new("secret", key => key.Secret, Literal: true),
    ];

    /// <summary>
    /// The table columns of <c>kyberware apps sdk-keys list</c>: <c>Prefix</c>, <c>Status</c>
    /// (<c>active</c> or <c>revoked</c>), <c>Created</c> and <c>ID</c>.
    /// </summary>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<SdkKeyResponse>> Table(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Prefix", key => key.Prefix),
            new("Status", Status),
            new("Created", key => DisplayFormat.Timestamp(key.CreatedAt, zone)),
            new("ID", key => FormatId(key.Id)),
        ];
    }

    /// <summary>The status of a key: <see cref="Active"/> or <see cref="Revoked"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The status.</returns>
    public static string Status(SdkKeyResponse key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.IsActive ? Active : Revoked;
    }

    /// <summary>An id in the <c>D</c> format.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The text.</returns>
    private static string FormatId(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
