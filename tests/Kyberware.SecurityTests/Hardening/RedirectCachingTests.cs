namespace Kyberware.SecurityTests.Hardening;

/// <summary>
/// No cache may keep the redirect of a short link. Its address has the click identifier of one visitor
/// and the store of that visitor's device, and a shared cache in front of the edge would hand both to
/// everybody else.
/// </summary>
/// <remarks>
/// Two places write such a redirect: the resolver, and the interstitial that the operator switched off.
/// The second one is easy to forget, because the resolver still takes it for a page.
/// </remarks>
public sealed class RedirectCachingTests : IDisposable
{
    private const string AndroidChrome =
        "Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) "
        + "Chrome/131.0.0.0 Mobile Safari/537.36";

    private const string TargetUrl = "https://www.example.com/promo";

    private readonly EdgeApiFactory _edge = new();

    [Theory]
    [InlineData("web")]
    [InlineData("store")]
    [InlineData("interstitial")]
    public async Task ARedirectWithAClickIdentifier_IsNeverStored(string slug)
    {
        _edge.Overrides["Kyberware:Edge:Interstitial:Enabled"] = "false";

        LinkSnapshot interstitial = FakeLinkStore.InterstitialLink(
            slug, TargetUrl, "https://play.google.com/store/apps/details?id=app");
        RoutingRule rule = interstitial.RoutingRules[0];

        LinkSnapshot link = slug switch
        {
            "web" => FakeLinkStore.WebLink(slug, TargetUrl),
            "store" => interstitial with
            {
                RoutingRules = [rule with { Then = rule.Then with { Interstitial = InterstitialMode.Never } }],
            },
            _ => interstitial,
        };

        _edge.Links.Add(FakeDomainConfigStore.KnownHost, link with { TenantConsentMode = ConsentMode.Full });

        using HttpClient client = _edge.CreateClientFrom("198.51.100.18");
        using HttpRequestMessage request = new(HttpMethod.Get, "/" + slug + "?dl_consent=all");
        request.Headers.TryAddWithoutValidation("User-Agent", AndroidChrome);

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Contains("dl_cid", response.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    /// <inheritdoc />
    public void Dispose() => _edge.Dispose();
}
