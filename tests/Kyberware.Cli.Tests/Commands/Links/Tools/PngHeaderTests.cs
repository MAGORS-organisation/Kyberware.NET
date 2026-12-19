using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class PngHeaderTests
{
    [Fact]
    public void The_width_is_read_from_the_ihdr_chunk()
    {
        Assert.True(PngHeader.TryReadWidth(ToolTestSupport.Png(1056), out int width));
        Assert.Equal(1056, width);
    }

    [Fact]
    public void Bytes_that_are_no_png_have_no_width()
    {
        byte[] svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"512\" height=\"512\"></svg>"u8.ToArray();

        Assert.False(PngHeader.TryReadWidth(svg, out int width));
        Assert.Equal(0, width);
    }

    [Fact]
    public void A_short_or_odd_png_has_no_width()
    {
        byte[] png = ToolTestSupport.Png(512);

        Assert.False(PngHeader.TryReadWidth(png.AsSpan(0, 19), out _));

        byte[] otherChunk = (byte[])png.Clone();
        otherChunk[12] = (byte)'I';
        otherChunk[13] = (byte)'D';
        otherChunk[14] = (byte)'A';
        otherChunk[15] = (byte)'T';
        Assert.False(PngHeader.TryReadWidth(otherChunk, out _));

        Assert.False(PngHeader.TryReadWidth(ToolTestSupport.Png(0), out _));
    }
}
