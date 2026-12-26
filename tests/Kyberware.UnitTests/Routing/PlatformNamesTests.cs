using Kyberware.Domain.Clients;
using Kyberware.Domain.Routing;
using Xunit;

namespace Kyberware.UnitTests.Routing;

/// <summary>
/// The platform names are a wire contract like the channel names: customers write them into routing
/// rules, the engine compares against them and the validator accepts exactly them. The spellings are
/// pinned here.
/// </summary>
public sealed class PlatformNamesTests
{
    [Theory]
    [InlineData(Platform.Unknown, "unknown")]
    [InlineData(Platform.Ios, "ios")]
    [InlineData(Platform.Android, "android")]
    [InlineData(Platform.Desktop, "desktop")]
    [InlineData(Platform.Other, "other")]
    public void From_ProducesTheExactWireName(Platform platform, string expected)
    {
        Assert.Equal(expected, PlatformNames.From(platform));
    }

    [Fact]
    public void From_UndefinedEnumValue_FallsBackToUnknown()
    {
        Assert.Equal("unknown", PlatformNames.From((Platform)99));
    }

    [Fact]
    public void All_HasEachNameOnce_AndTryParseReadsIt()
    {
        Assert.Equal(["android", "desktop", "ios", "other", "unknown"], PlatformNames.All.Order(StringComparer.Ordinal));

        foreach (string name in PlatformNames.All)
        {
            Assert.True(PlatformNames.TryParse(name, out Platform platform));
            Assert.Equal(name, PlatformNames.From(platform));
        }
    }

    [Theory]
    [InlineData("IOS", Platform.Ios)]
    [InlineData("  Android ", Platform.Android)]
    public void TryParse_IgnoresCaseAndWhiteSpaceAround(string name, Platform expected)
    {
        Assert.True(PlatformNames.TryParse(name, out Platform platform));
        Assert.Equal(expected, platform);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("iphone")]
    [InlineData("1")]
    public void TryParse_AnotherText_IsNoPlatform(string? name)
    {
        Assert.False(PlatformNames.TryParse(name, out Platform platform));
        Assert.Equal(Platform.Unknown, platform);
    }
}
