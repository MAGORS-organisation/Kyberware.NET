using Kyberware.Control.Features.Shared;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>The identifier of a short link has one form in each path, each query string and each body.</summary>
public sealed class LinkIdTests
{
    [Fact]
    public void ALinkIdentifier_IsANumberOf64Bits()
    {
        Assert.True(LinkId.TryParse("7319422148110589953", out long id));
        Assert.Equal(7319422148110589953, id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("autumn")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("1.0")]
    [InlineData("1,000")]
    [InlineData("0x1")]
    [InlineData("9223372036854775808")]
    public void AnotherForm_IsNoIdentifier(string? value) => Assert.False(LinkId.TryParse(value, out _));
}
