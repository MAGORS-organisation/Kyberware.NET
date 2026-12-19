using System.Buffers.Binary;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Reads the width of a PNG image from its <c>IHDR</c> chunk, which always follows the signature. The
/// edge draws whole pixels per module, so the width of a QR image can differ from the size asked for.
/// </summary>
internal static class PngHeader
{
    /// <summary>Where the width starts: signature (8), chunk length (4), chunk type (4).</summary>
    private const int WidthOffset = 16;

    /// <summary>The shortest prefix that holds the width.</summary>
    private const int MinimumLength = WidthOffset + 4;

    /// <summary>Where the type of the first chunk starts.</summary>
    private const int ChunkTypeOffset = 12;

    /// <summary>The eight bytes every PNG file starts with.</summary>
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Reads the width of a PNG image.</summary>
    /// <param name="bytes">The image bytes.</param>
    /// <param name="width">The width in pixels, or 0 when it cannot be read.</param>
    /// <returns><see langword="true"/> when the bytes start like a PNG image whose first chunk is <c>IHDR</c>.</returns>
    public static bool TryReadWidth(ReadOnlySpan<byte> bytes, out int width)
    {
        width = 0;
        if (bytes.Length < MinimumLength
            || !bytes.StartsWith(Signature)
            || !bytes.Slice(ChunkTypeOffset, 4).SequenceEqual("IHDR"u8))
        {
            return false;
        }

        uint value = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(WidthOffset, 4));
        if (value is 0 or > int.MaxValue)
        {
            return false;
        }

        width = (int)value;
        return true;
    }
}
