using System.Globalization;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The short form of an id the server issues: its last 8 hex digits, lower case. Every such id is a
/// UUID v7, whose first 8 hex digits are the top of a millisecond timestamp and so are shared by
/// everything created within about 65 seconds, while its last 8 are random. Tables show the short id
/// in an <c>ID</c> column; JSON, YAML and CSV carry the whole id.
/// </summary>
/// <remarks>
/// A typed short form (<see cref="IsShortForm(string)"/>) matches the ids whose <c>N</c> form ends
/// with its hex digits, ignoring case (<see cref="Match{T}(IReadOnlyList{T}, Func{T, Guid}, string)"/>).
/// The commands word the answers: a text with too few digits (<see cref="IsTooShort(string)"/>) is a
/// usage error, no match is "not found", and several matches list the whole ids.
/// </remarks>
internal static class ShortId
{
    /// <summary>The number of hex digits of a short id.</summary>
    public const int Length = 8;

    /// <summary>The short id of an id: its last 8 hex digits, lower case.</summary>
    /// <param name="id">The id.</param>
    /// <returns>For example <c>2e4f8c13</c> for <c>3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13</c>.</returns>
    public static string Of(Guid id) => id.ToString("N", CultureInfo.InvariantCulture)[^Length..];

    /// <summary>
    /// Whether a text, trimmed, is a short form: only hex digits and hyphens, at least 8 hex digits, and
    /// not a whole GUID.
    /// </summary>
    /// <param name="text">The text as typed.</param>
    /// <returns><see langword="true"/> for a short form such as <c>2e4f8c13</c> or <c>0b7d-2e4f8c13</c>.</returns>
    public static bool IsShortForm(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.Trim();
        return CountHexDigits(trimmed) >= Length && !Guid.TryParse(trimmed, out _);
    }

    /// <summary>Whether a text, trimmed, looks like a short form with too few digits: only hex digits and hyphens, 1 to 7 hex digits.</summary>
    /// <param name="text">The text as typed.</param>
    /// <returns><see langword="true"/> for a text such as <c>2e4f</c>.</returns>
    public static bool IsTooShort(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int digits = CountHexDigits(text.Trim());
        return digits is > 0 and < Length;
    }

    /// <summary>The items whose id ends with the hex digits of a text, ignoring case, in list order.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items.</param>
    /// <param name="id">Reads the id of an item.</param>
    /// <param name="text">The short form as typed; its hyphens are ignored.</param>
    /// <returns>The matching items; none when the text holds no hex digit.</returns>
    public static IReadOnlyList<T> Match<T>(IReadOnlyList<T> items, Func<T, Guid> id, string text)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(text);

        string digits = string.Concat(text.Where(char.IsAsciiHexDigit));
        if (digits.Length == 0)
        {
            return [];
        }

        return [.. items.Where(item => EndsWith(id(item), digits))];
    }

    /// <summary>Whether the <c>N</c> form of an id ends with hex digits, ignoring case.</summary>
    /// <param name="id">The id.</param>
    /// <param name="digits">The hex digits.</param>
    /// <returns><see langword="true"/> when the id ends with them.</returns>
    private static bool EndsWith(Guid id, string digits) =>
        id.ToString("N", CultureInfo.InvariantCulture).EndsWith(digits, StringComparison.OrdinalIgnoreCase);

    /// <summary>Counts the hex digits of a text made only of hex digits and hyphens.</summary>
    /// <param name="text">The trimmed text.</param>
    /// <returns>The number of hex digits, or 0 when the text holds any other character.</returns>
    private static int CountHexDigits(string text)
    {
        int digits = 0;
        foreach (char c in text)
        {
            if (char.IsAsciiHexDigit(c))
            {
                digits++;
            }
            else if (c != '-')
            {
                return 0;
            }
        }

        return digits;
    }
}
