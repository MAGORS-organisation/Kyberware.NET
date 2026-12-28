namespace Kyberware.Control.Features.Attribution;

/// <summary>Cuts a text of an SDK to the length that is stored.</summary>
internal static class ClippedText
{
    /// <summary>The characters of the version of an app that are stored.</summary>
    internal const int AppVersionLength = 64;

    /// <summary>The characters of the name of an event that are stored.</summary>
    internal const int EventNameLength = 128;

    /// <summary>Removes the white space at the ends of a text and cuts it to a length.</summary>
    /// <param name="value">The text as received.</param>
    /// <param name="maximum">The most characters (UTF-16 code units) that stay.</param>
    /// <returns>The text, or <see langword="null"/> for one that has only white space.</returns>
    /// <remarks>
    /// An emoji has two UTF-16 code units. PostgreSQL cannot store one of them alone, and then the write of the whole
    /// request fails. So the cut comes before such a character and not in the middle of it.
    /// </remarks>
    public static string? Of(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();

        if (trimmed.Length <= maximum)
        {
            return trimmed;
        }

        return char.IsHighSurrogate(trimmed[maximum - 1]) ? trimmed[..(maximum - 1)] : trimmed[..maximum];
    }
}
