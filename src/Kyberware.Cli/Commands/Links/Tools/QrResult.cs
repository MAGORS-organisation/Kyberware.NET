namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>The document <c>kyberware links qr</c> writes in the JSON, YAML and CSV formats.</summary>
internal sealed record QrResult
{
    /// <summary>The id of the link (<c>link_id</c>).</summary>
    public required string LinkId { get; init; }

    /// <summary>The short URL of the link.</summary>
    public required string ShortUrl { get; init; }

    /// <summary>The address of the QR image the server names for the link.</summary>
    public required string QrUrl { get; init; }

    /// <summary>The address the QR code encodes: <c>https://&lt;host&gt;/&lt;slug&gt;</c>.</summary>
    public required string EncodedUrl { get; init; }

    /// <summary>The file the image was saved to, as typed or the default name.</summary>
    public required string File { get; init; }

    /// <summary>The image format: <c>svg</c> or <c>png</c>.</summary>
    public required string Format { get; init; }

    /// <summary>The size asked for with <c>--size</c>, or <see langword="null"/> when none was given.</summary>
    public int? Size { get; init; }

    /// <summary>The width of a PNG image in pixels, read from the image; <see langword="null"/> for SVG.</summary>
    public int? Width { get; init; }

    /// <summary>The size of the file in bytes.</summary>
    public required long Bytes { get; init; }
}
