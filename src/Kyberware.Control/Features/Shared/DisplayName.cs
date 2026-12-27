namespace Kyberware.Control.Features.Shared;

/// <summary>
/// The one rule for the display names of tenants, API keys and link templates.
/// </summary>
internal static class DisplayName
{
    /// <summary>Longest display name accepted.</summary>
    internal const int MaxLength = 200;

    /// <summary>The message for a name that breaks the rule. The answer has it under the name of the field.</summary>
    internal static readonly string Rule = string.Create(
        CultureInfo.InvariantCulture, $"A display name has 1 to {MaxLength} characters and no control characters.");

    /// <summary>Reads a display name.</summary>
    /// <param name="value">The name as received.</param>
    /// <param name="name">The name without the white space at its ends.</param>
    /// <returns><see langword="true"/> when the name can be stored.</returns>
    /// <remarks>PostgreSQL cannot store U+0000, and no other control character belongs in a name either.</remarks>
    internal static bool TryRead(string? value, out string name)
    {
        name = value?.Trim() ?? string.Empty;

        return name.Length is > 0 and <= MaxLength && !name.Any(char.IsControl);
    }
}
