namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Reads the identifier of a short link from a path, a query string or a body.
/// </summary>
/// <remarks>
/// A link identifier is a 64 bit Snowflake and travels as text, because JSON numbers above 2^53 are
/// not safe in every client. It has only decimal digits: with a sign or with white space, one link
/// would have many identifiers.
/// </remarks>
internal static class LinkId
{
    /// <summary>Reads an identifier.</summary>
    /// <param name="value">The text.</param>
    /// <param name="id">The identifier.</param>
    /// <returns><see langword="true"/> when the text is a link identifier. No link needs to have it.</returns>
    internal static bool TryParse(string? value, out long id) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}
