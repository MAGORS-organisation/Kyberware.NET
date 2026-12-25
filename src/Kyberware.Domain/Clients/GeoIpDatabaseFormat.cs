using System.Text;

namespace Kyberware.Domain.Clients;

/// <summary>
/// What a file in the MaxMind format says about itself at its end. Both services ask it: the control plane
/// before it installs a download, and the edge node before it gives a file to the reader library.
/// </summary>
/// <remarks>
/// The library itself is not a good way to find this out. It copies the whole file into memory first and, when
/// it then refuses the content, it never releases this copy.
/// </remarks>
public static class GeoIpDatabaseFormat
{
    /// <summary>How far from the end of a file its metadata can start, in bytes. The format sets this limit.</summary>
    public const int MaxMetadataBytes = 128 * 1024;

    /// <summary>The bytes that introduce the metadata.</summary>
    private static readonly byte[] MetadataMarker = [0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8];

    /// <summary>The key of the edition: a string (010 in the first three bits) of 13 bytes.</summary>
    private static readonly byte[] EditionKey = [0b010_01101, .. "database_type"u8];

    /// <summary>Reads the edition of a database, for example <c>GeoLite2-Country</c>.</summary>
    /// <param name="end">The last <see cref="MaxMetadataBytes"/> of the file, or the whole file when it is smaller.</param>
    /// <param name="edition">
    /// The edition, or <see langword="null"/> when the metadata does not have it in the usual form. Only the
    /// reader can tell then.
    /// </param>
    /// <returns>
    /// <see langword="false"/> when the file has no metadata, thus it is incomplete or is not a database.
    /// </returns>
    public static bool TryReadEdition(ReadOnlySpan<byte> end, out string? edition)
    {
        edition = null;

        int marker = end.LastIndexOf(MetadataMarker);

        if (marker < 0)
        {
            return false;
        }

        ReadOnlySpan<byte> metadata = end[(marker + MetadataMarker.Length)..];
        int key = metadata.IndexOf(EditionKey);

        if (key >= 0)
        {
            edition = ReadString(metadata[(key + EditionKey.Length)..]);
        }

        return true;
    }

    /// <summary>Whether the edge node can read a country from a database of this edition.</summary>
    /// <param name="edition">The edition, as the metadata has it.</param>
    /// <returns><see langword="true"/> for a City or a Country edition.</returns>
    /// <remarks>The reader library answers only when the edition has one of these exact words in it.</remarks>
    public static bool HasCountries(string edition)
    {
        ArgumentNullException.ThrowIfNull(edition);

        return edition.Contains("City", StringComparison.Ordinal)
            || edition.Contains("Country", StringComparison.Ordinal);
    }

    /// <summary>Reads a string value: three bits for the type, five bits for the length, and the text.</summary>
    private static string? ReadString(ReadOnlySpan<byte> value)
    {
        if (value.Length < 2 || value[0] >> 5 != 0b010)
        {
            return null;
        }

        int length = value[0] & 0b11111;

        return length switch
        {
            < 29 => Text(value[1..], length),

            // The next byte has the rest of the length.
            29 => Text(value[2..], 29 + value[1]),

            // Longer than 284 bytes, which is not the name of an edition.
            _ => null,
        };
    }

    private static string? Text(ReadOnlySpan<byte> bytes, int length) =>
        bytes.Length >= length ? Encoding.UTF8.GetString(bytes[..length]) : null;
}
