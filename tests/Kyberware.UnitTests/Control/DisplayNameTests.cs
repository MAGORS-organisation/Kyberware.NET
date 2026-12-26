using Kyberware.Control.Features.Shared;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>One rule for the names of tenants, API keys and link templates.</summary>
public sealed class DisplayNameTests
{
    [Theory]
    [InlineData("a", "a")]
    [InlineData("  Marketing \r\n", "Marketing")]
    [InlineData("Jarná kampaň 🌷", "Jarná kampaň 🌷")]
    public void AUsableName_IsReadWithoutTheWhiteSpaceAtItsEnds(string value, string expected)
    {
        Assert.True(DisplayName.TryRead(value, out string name));
        Assert.Equal(expected, name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    [InlineData("a\u0085b")]
    public void ANameWithoutText_OrWithAControlCharacter_IsRefused(string? value) =>
        Assert.False(DisplayName.TryRead(value, out _));

    [Fact]
    public void TheLimit_Is200Characters_WithoutTheWhiteSpaceAtTheEnds()
    {
        Assert.True(DisplayName.TryRead(" " + new string('a', 200) + " ", out string name));
        Assert.Equal(200, name.Length);
        Assert.False(DisplayName.TryRead(new string('a', 201), out _));
    }
}
