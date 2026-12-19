using System.Globalization;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// The columns of <c>kyberware keys list</c>, the CSV row of <c>kyberware keys create</c>, and the text
/// the key commands show for a key's name, scopes and times.
/// </summary>
internal static class KeyColumns
{
    /// <summary>What the <c>Name</c> cell adds for the key this invocation sends.</summary>
    public const string InUse = " (in use)";

    /// <summary>
    /// The table columns of <c>kyberware keys list</c>: <c>Name</c> (with <see cref="InUse"/> for the key
    /// in use), <c>Prefix</c>, <c>Role</c>, <c>Scopes</c>, <c>Expires</c>, <c>Last used</c> and
    /// <c>Status</c>.
    /// </summary>
    /// <param name="prefixInUse">The prefix of the key this invocation sends, or <see langword="null"/>.</param>
    /// <param name="now">The instant the status is judged at.</param>
    /// <param name="zone">The time zone times are shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<ApiKeyResponse>> Table(string? prefixInUse, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("Name", key => Name(key) + (IsInUse(key, prefixInUse) ? InUse : string.Empty)),
            new("Prefix", key => key.Prefix),
            new("Role", key => key.Role),
            new("Scopes", key => Scopes(key.Scopes)),
            new("Expires", key => KeyState.ExpiresText(key, zone)),
            new("Last used", key => DisplayFormat.Timestamp(key.LastUsedAt, zone) ?? KeyState.Never),
            new("Status", key => KeyState.Of(key, now)),
        ];
    }

    /// <summary>
    /// The CSV columns of <c>kyberware keys list</c>:
    /// <c>id,name,prefix,role,scopes,status,expires_at,last_used_at,revoked_at,created_at</c>. Scopes are
    /// joined with <c>;</c>, times are ISO 8601 and empty when absent.
    /// </summary>
    /// <param name="now">The instant the status is judged at.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<ApiKeyResponse>> Csv(DateTimeOffset now) =>
    [
        new("id", key => Id(key.Id)),
        new("name", key => key.Name),
        new("prefix", key => key.Prefix),
        new("role", key => key.Role),
        new("scopes", key => string.Join(';', key.Scopes ?? [])),
        new("status", key => KeyState.Of(key, now)),
        new("expires_at", key => Iso(key.ExpiresAt)),
        new("last_used_at", key => Iso(key.LastUsedAt)),
        new("revoked_at", key => Iso(key.RevokedAt)),
        new("created_at", key => DisplayFormat.Iso(key.CreatedAt)),
    ];

    /// <summary>
    /// The CSV row of <c>kyberware keys create</c>, <c>id,name,prefix,role,expires_at,secret</c>, as
    /// label/value pairs; the JSON and YAML formats serialize the created key itself.
    /// </summary>
    /// <param name="created">The created key.</param>
    /// <returns>The pairs.</returns>
    public static IReadOnlyList<(string Label, string? Value)> CreatedRow(ApiKeyCreatedResponse created)
    {
        ArgumentNullException.ThrowIfNull(created);

        return
        [
            ("id", Id(created.Id)),
            ("name", created.Name),
            ("prefix", created.Prefix),
            ("role", created.Role),
            ("expires_at", Iso(created.ExpiresAt)),
            ("secret", created.Secret),
        ];
    }

    /// <summary>The name of a key as the commands show it to people (<see cref="DisplayName"/>).</summary>
    /// <param name="key">The key.</param>
    /// <returns>The name to print.</returns>
    public static string Name(ApiKeyResponse key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return DisplayName(key.Name);
    }

    /// <summary>
    /// A key name as the commands show it to people: anything in it that has the shape of a key replaced
    /// (<see cref="ApiKeyShape.RedactKeys"/>, for a key pasted as the name), then every invisible
    /// character, such as a bidirectional override, shown as U+FFFD (<see cref="TerminalText.Reveal"/>).
    /// </summary>
    /// <param name="name">The name as the server returns it, or <see langword="null"/>.</param>
    /// <returns>The name to print.</returns>
    public static string DisplayName(string? name) => TerminalText.Reveal(ApiKeyShape.RedactKeys(name ?? string.Empty));

    /// <summary>Scopes as the key commands show them: joined with commas, or <see cref="AuthCommands.NoScopes"/> for none.</summary>
    /// <param name="scopes">The scopes; empty means the role alone decides.</param>
    /// <returns>The text.</returns>
    public static string Scopes(IReadOnlyList<string>? scopes) =>
        scopes is { Count: > 0 } ? string.Join(", ", scopes) : AuthCommands.NoScopes;

    /// <summary>A key id in the <c>D</c> format.</summary>
    /// <param name="id">The id.</param>
    /// <returns>For example <c>0193a7c2-0000-7000-8000-00000000f001</c>.</returns>
    public static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Whether a key is the one this invocation sends.</summary>
    /// <param name="key">The key.</param>
    /// <param name="prefixInUse">The prefix of the key in use, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the prefixes are equal (ordinal).</returns>
    public static bool IsInUse(ApiKeyResponse key, string? prefixInUse)
    {
        ArgumentNullException.ThrowIfNull(key);
        return prefixInUse is not null && string.Equals(key.Prefix, prefixInUse, StringComparison.Ordinal);
    }

    /// <summary>An optional instant for CSV.</summary>
    /// <param name="value">The instant, or <see langword="null"/>.</param>
    /// <returns>ISO 8601, or <see langword="null"/> (an empty cell).</returns>
    private static string? Iso(DateTimeOffset? value) => value is DateTimeOffset instant ? DisplayFormat.Iso(instant) : null;
}
