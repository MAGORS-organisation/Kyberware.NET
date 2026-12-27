using Kyberware.Control.Features.Attribution;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>PostgreSQL cannot store half of a character that has two UTF-16 code units.</summary>
public sealed class ClippedTextTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(" \t", null)]
    [InlineData(" ab ", "ab")]
    [InlineData("abcd", "abcd")]
    [InlineData("abcde", "abcd")]
    [InlineData("ab\U0001F600", "ab\U0001F600")]
    [InlineData("abc\U0001F600", "abc")]
    [InlineData("\U0001F600\U0001F601\U0001F602", "\U0001F600\U0001F601")]
    public void ATextIsCut_BeforeTheCharacterThatDoesNotFit(string? value, string? expected) =>
        Assert.Equal(expected, ClippedText.Of(value, maximum: 4));
}
