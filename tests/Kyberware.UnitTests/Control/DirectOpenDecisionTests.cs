using Kyberware.Domain.Clients;
using Kyberware.Domain.Routing;
using Kyberware.UnitTests.Routing;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The operating system opens an installed app with a short link, and the app asks
/// <c>POST /v1/resolve-link</c> for its deep link. The interstitial mode of a rule decides how a browser is
/// answered. It once decided this answer too: with <c>interstitial: never</c> the app got
/// <c>matched: false</c> and opened without its deep link.
/// </summary>
public sealed class DirectOpenDecisionTests
{
    private static readonly RoutingEngine Engine = new(new FrozenClock(TestClients.Now));

    [Theory]
    [InlineData(InterstitialMode.Auto)]
    [InlineData(InterstitialMode.Always)]
    [InlineData(InterstitialMode.Never)]
    public void OpensApp_FollowsTheActionAndNotTheInterstitialMode(InterstitialMode mode)
    {
        foreach (Platform phone in new[] { Platform.Ios, Platform.Android })
        {
            Assert.True(OpensApp(RoutingActionKind.AppOnly, mode, phone), $"app_only on {phone}");
            Assert.True(OpensApp(RoutingActionKind.AppOrStore, mode, phone), $"app_or_store on {phone}");
        }

        foreach (Platform platform in Enum.GetValues<Platform>())
        {
            Assert.False(OpensApp(RoutingActionKind.Web, mode, platform), $"web on {platform}");
            Assert.False(OpensApp(RoutingActionKind.StoreOnly, mode, platform), $"store_only on {platform}");
            Assert.False(OpensApp(RoutingActionKind.Block, mode, platform), $"block on {platform}");
        }
    }

    [Theory]
    [InlineData(Platform.Desktop)]
    [InlineData(Platform.Other)]
    [InlineData(Platform.Unknown)]
    public void OpensApp_AppOrStoreOnAPlatformWithoutAStore_IsADirectOpenOnlyWithAlways(Platform platform)
    {
        Assert.False(OpensApp(RoutingActionKind.AppOrStore, InterstitialMode.Auto, platform));
        Assert.False(OpensApp(RoutingActionKind.AppOrStore, InterstitialMode.Never, platform));
        Assert.True(OpensApp(RoutingActionKind.AppOrStore, InterstitialMode.Always, platform));
    }

    /// <summary>Evaluates one rule for the client that the endpoint builds, and asks what the endpoint asks.</summary>
    private static bool OpensApp(RoutingActionKind action, InterstitialMode mode, Platform platform)
    {
        RuleAction then = new()
        {
            Action = action,
            Url = "https://web.example.com/",
            StoreUrl = "https://apps.apple.com/app/id123456789",
            Interstitial = mode,
        };
        RoutingDecision decision = Engine.Evaluate(
            [TestClients.Rule("only", null, then)],
            TestClients.Client(platform, ClientChannel.NativeApp),
            TestClients.NoConsent,
            clickId: string.Empty);

        return AttributionEndpointExtensions.OpensApp(decision, platform);
    }
}
