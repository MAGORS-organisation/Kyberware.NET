using Kyberware.Domain.Clients;
using Kyberware.Domain.Primitives;
using Kyberware.Edge.Clients;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The application tokens of a user agent. They decide whether a request counts as coming from an
/// application, and the one that carries an application version is the only input an
/// <c>app_version</c> routing rule has at the edge. The shipped SDKs' own product tokens carry the
/// SDK release, and reading that as the application release would make such a rule compare the wrong
/// number without any error.
/// </summary>
public sealed class WebViewCatalogTests
{
    /// <summary>What the iOS SDK's HTTP client sends (<c>KyberwareAPI.makeRequest</c>).</summary>
    private const string IosSdkClient = "KyberwareSDK-iOS/1.0.0-a2 (ios)";

    /// <summary>What the Android SDK's HTTP client sends (<c>KyberwareApi.USER_AGENT</c>).</summary>
    private const string AndroidSdkClient = "kyberware-android/1.0.0-a2";

    private const string MobileSafari =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
        "Version/17.5 Mobile/15E148 Safari/604.1";

    /// <summary>A WKWebView the application controls, with the application token appended.</summary>
    private const string AppWebView =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
        "Mobile/21E219 KyberwareSdk/3.2.0";

    [Theory]
    [InlineData(IosSdkClient)]
    [InlineData(AndroidSdkClient)]
    [InlineData("KyberwareSdk/3.2.0")]
    [InlineData("kyberwaresdk/3.2.0")]
    [InlineData("KYBERWARE-ANDROID/1.0.0")]
    [InlineData(AppWebView)]
    public void Classify_ApplicationToken_IsTheNativeAppChannel(string userAgent) =>
        Assert.Equal(ClientChannel.NativeApp, WebViewCatalog.Classify(userAgent));

    [Fact]
    public void Classify_OrdinaryBrowser_IsNotAnApplication() =>
        Assert.Equal(ClientChannel.Browser, WebViewCatalog.Classify(MobileSafari));

    [Theory]
    [InlineData("KyberwareSdk/3.2.0", "3.2.0")]
    [InlineData("KyberwareSdk/3.2.0 (Android 14; Pixel 8)", "3.2.0")]
    [InlineData("kyberwaresdk/10.04", "10.04")]
    [InlineData("KyberwareSdk/3.2.0-beta.1", "3.2.0")]
    [InlineData(AppWebView, "3.2.0")]
    [InlineData(MobileSafari + " KyberwareSdk/3.2", "3.2")]
    [InlineData(IosSdkClient + " KyberwareSdk/4.1.0", "4.1.0")]
    [InlineData(AndroidSdkClient + " KyberwareSdk/4.1.0", "4.1.0")]
    public void ReadAppVersion_ApplicationToken_YieldsTheApplicationVersion(string userAgent, string expected) =>
        Assert.Equal(expected, WebViewCatalog.ReadAppVersion(userAgent));

    [Theory]
    [InlineData(IosSdkClient)]
    [InlineData(AndroidSdkClient)]
    public void ReadAppVersion_ShippedSdkClient_IsNotAnApplicationVersion(string userAgent) =>
        Assert.Null(WebViewCatalog.ReadAppVersion(userAgent));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(MobileSafari)]
    [InlineData("KyberwareSdk/")]
    [InlineData("KyberwareSdk/abc")]
    [InlineData("KyberwareSdk/ 3.2.0")]
    public void ReadAppVersion_NoUsableToken_YieldsNothing(string? userAgent) =>
        Assert.Null(WebViewCatalog.ReadAppVersion(userAgent));

    [Theory]
    [InlineData(VersionComparer.MaxInputLength, true)]
    [InlineData(VersionComparer.MaxInputLength + 1, false)]
    [InlineData(30_000, false)]
    public void ReadAppVersion_ALongerRunThanARuleCanCompare_IsNotAVersion(int length, bool isVersion)
    {
        string run = string.Concat(Enumerable.Repeat("1.", (length + 1) / 2))[..length];

        Assert.Equal(isVersion ? run : null, WebViewCatalog.ReadAppVersion("KyberwareSdk/" + run));
    }
}
