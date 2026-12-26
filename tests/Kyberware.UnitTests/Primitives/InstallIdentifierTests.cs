using Kyberware.Domain.Primitives;

using Xunit;

namespace Kyberware.UnitTests.Primitives;

/// <summary>
/// The rule for an <c>install_id</c>. The integration suite shows that each identifier that passes can be erased.
/// </summary>
public sealed class InstallIdentifierTests
{
    [Theory]
    [InlineData("3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13")]
    [InlineData("a")]
    [InlineData("...")]
    [InlineData(".a")]
    [InlineData("a%2Fb")]
    [InlineData("a\\b?c#d&e=f+g")]
    [InlineData("caf\u00E9:\U0001F600")]
    public void AnIdentifierThatThePathCanCarry_IsUsable(string value) =>
        Assert.True(InstallIdentifier.IsUsable(value, InstallIdentifier.MaxLength));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a\u00A0b")]
    [InlineData("a\n")]
    [InlineData("a\0b")]
    [InlineData("a\u009Bb")]
    [InlineData("/")]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData("..")]
    public void AnIdentifierThatCouldNotBeErased_IsNotUsable(string? value) =>
        Assert.False(InstallIdentifier.IsUsable(value, InstallIdentifier.MaxLength));

    [Fact]
    public void TheLengthIsTheOneOfTheRoute_AndTheRuleNamesIt()
    {
        Assert.True(InstallIdentifier.IsUsable(new string('a', 128), maxLength: 128));
        Assert.False(InstallIdentifier.IsUsable(new string('a', 129), maxLength: 128));
        Assert.Equal(
            "An install_id has 1 to 128 characters, without white space, control characters and slashes, and it is not '.' or '..'.",
            InstallIdentifier.Rule(128));
    }
}
