namespace Kyberware.Edge.Rendering;

/// <summary>
/// Selects the language of a page from the <c>Accept-Language</c> header of the request.
/// </summary>
/// <remarks>
/// <para>
/// Only a rendered page asks: a redirect has no text, so the path that answers with a 302 does not pay
/// for this. The header is read in one pass over its characters and nothing is allocated.
/// </para>
/// <para>
/// The rules are those of RFC 9110 §12.5.4 with the lookup of RFC 4647 §3.4: the highest weight wins,
/// of two equal weights the first one, a weight of zero refuses the language, and only the primary
/// subtag counts, because no text here is regional (<c>de-AT</c> is <c>de</c>). <c>*</c> means the
/// default. An entry that cannot be read is skipped, and a header that names none of the languages gets
/// English: a page in a language the visitor did not ask for is better than a 406.
/// </para>
/// </remarks>
internal static class PageLanguage
{
    /// <summary>Longest part of the header that counts, in characters.</summary>
    /// <remarks>
    /// The client chooses the header. A browser with ten languages sends about a hundred characters;
    /// without a limit, 32 kB of commas would cost a page a third of a millisecond.
    /// </remarks>
    internal const int MaxHeaderLength = 1_024;

    /// <summary>The languages of the pages. The first one is the default.</summary>
    /// <remarks>
    /// The list lives here and not in <see cref="PageStrings"/>, whose languages are initialised in
    /// separate files: the order of static initialisers across the files of one type is not defined, so
    /// a list there could hold a <see langword="null"/>.
    /// </remarks>
    private static readonly PageStrings[] Supported =
        [PageStrings.English, PageStrings.Slovak, PageStrings.Czech, PageStrings.German];

    /// <summary>Every language a page can have, the default first.</summary>
    internal static ReadOnlySpan<PageStrings> All => Supported;

    /// <summary>The language of a page without a usable <c>Accept-Language</c> header.</summary>
    internal static PageStrings Default => Supported[0];

    /// <summary>Selects the texts for a request.</summary>
    /// <param name="acceptLanguage">The value of the <c>Accept-Language</c> header; untrusted.</param>
    /// <returns>The texts of the best language, or <see cref="Default"/>.</returns>
    internal static PageStrings Select(ReadOnlySpan<char> acceptLanguage)
    {
        ReadOnlySpan<char> rest = acceptLanguage[..Math.Min(acceptLanguage.Length, MaxHeaderLength)];

        PageStrings? best = null;
        double bestWeight = 0;

        while (!rest.IsEmpty)
        {
            int comma = rest.IndexOf(',');
            ReadOnlySpan<char> entry = comma < 0 ? rest : rest[..comma];
            rest = comma < 0 ? default : rest[(comma + 1)..];

            int semicolon = entry.IndexOf(';');
            PageStrings? candidate = Find((semicolon < 0 ? entry : entry[..semicolon]).Trim());

            if (candidate is null)
            {
                continue;
            }

            double weight = semicolon < 0 ? 1 : Weight(entry[(semicolon + 1)..].Trim());

            // Greater, not greater or equal: of two languages with the same weight the first one wins.
            if (weight > bestWeight)
            {
                best = candidate;
                bestWeight = weight;
            }
        }

        return best ?? Default;
    }

    /// <summary>Finds the texts for one language range, or nothing when no page has that language.</summary>
    private static PageStrings? Find(ReadOnlySpan<char> range)
    {
        if (range is "*")
        {
            return Default;
        }

        int dash = range.IndexOf('-');
        ReadOnlySpan<char> primary = dash < 0 ? range : range[..dash];

        foreach (PageStrings strings in Supported)
        {
            if (primary.Equals(strings.LanguageTag, StringComparison.OrdinalIgnoreCase))
            {
                return strings;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a <c>q=</c> parameter. Zero, which refuses the language, for one that cannot be read or that
    /// is outside the range from 0 to 1.
    /// </summary>
    private static double Weight(ReadOnlySpan<char> parameter) =>
        parameter.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
        && double.TryParse(parameter[2..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double weight)
        && weight is > 0 and <= 1
            ? weight
            : 0;
}
