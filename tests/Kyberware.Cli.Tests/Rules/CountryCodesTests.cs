using Kyberware.Cli.Rules;

namespace Kyberware.Cli.Tests.Rules;

public sealed class CountryCodesTests
{
    [Theory]
    [InlineData("CZE", "CZ")]
    [InlineData("svk", "SK")]
    [InlineData(" deu ", "DE")]
    [InlineData("GBR", "GB")]
    [InlineData("USA", "US")]
    [InlineData("ALA", "AX")]
    [InlineData("SGS", "GS")]
    [InlineData("ZWE", "ZW")]
    public void Assigned_alpha3_codes_map_to_alpha2(string alpha3, string alpha2)
    {
        Assert.Equal(alpha2, CountryCodes.FromAlpha3(alpha3));
    }

    [Theory]
    [InlineData("CZ")]
    [InlineData("XXX")]
    [InlineData("UK")]
    [InlineData("EUR")]
    [InlineData("Czechia")]
    [InlineData("")]
    [InlineData("  ")]
    public void Other_text_has_no_alpha2_code(string value)
    {
        Assert.Null(CountryCodes.FromAlpha3(value));
    }

    [Fact]
    public void Table_holds_every_officially_assigned_code()
    {
        Assert.Equal(249, CountryCodes.Count);
    }
}
