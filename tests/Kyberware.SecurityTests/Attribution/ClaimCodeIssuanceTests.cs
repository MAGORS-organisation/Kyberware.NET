using Kyberware.Crypto;
using Kyberware.Domain.Entities;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.SecurityTests.Attribution;

/// <summary>
/// The iOS interstitial shows a claim code only when the code can be redeemed.
/// </summary>
/// <remarks>
/// <para>
/// Redemption links an installation to a click, which the control plane allows only under the
/// <c>full</c> consent mode. A code shown under <c>aggregate_only</c> could never be redeemed — the
/// user would type it into the app and get nothing — and under <c>off</c> issuing it would store a
/// click identifier the mode promises is never stored. A code whose row could not be written is just
/// as unredeemable, so it is not shown either.
/// </para>
/// <para>
/// A code whose row belongs to somebody else is worse than unredeemable: it redeems as the other
/// click. The writer leaves a live row with the same code alone and says so, and the page then shows
/// a freshly drawn code or none at all.
/// </para>
/// </remarks>
public sealed class ClaimCodeIssuanceTests : IDisposable
{
    private const string IosSafari =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) "
        + "Version/18.0 Mobile/15E148 Safari/604.1";

    private const string StoreUrl = "https://apps.apple.com/app/id123456789";

    private readonly EdgeApiFactory _factory = new();

    [Theory]
    [InlineData(ConsentMode.AggregateOnly)]
    [InlineData(ConsentMode.Off)]
    public async Task Interstitial_UnderAModeThatCannotRedeem_ShowsAndStoresNoCode(ConsentMode mode)
    {
        Seed("no-code", mode);

        string page = await FetchAsync("/no-code");

        Assert.DoesNotContain("one-time code", page, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_factory.ClaimCodes.Records);
    }

    [Fact]
    public async Task Interstitial_UnderFullMode_ShowsTheCodeItStored()
    {
        Seed("with-code", ConsentMode.Full);

        string page = await FetchAsync("/with-code?dl_consent=all");

        ClaimCodeRecord record = Assert.Single(_factory.ClaimCodes.Records);
        Assert.Contains("one-time code", page, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TimeSpan.FromMinutes(60), record.ExpiresAt - record.CreatedAt);

        // The page waits for the user: the store anchor is there, the timed redirect is not.
        Assert.Contains("href=\"" + StoreUrl, page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kyberware-delay", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_UnderFullModeWithoutConsentOrWithGpc_StoresAndShowsNoCode()
    {
        Seed("no-consent-code", ConsentMode.Full);

        string beforeConsent = await FetchAsync("/no-consent-code");

        Assert.DoesNotContain("one-time code", beforeConsent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("action=\"/_dl/consent\"", beforeConsent, StringComparison.Ordinal);
        Assert.Empty(_factory.ClaimCodes.Records);

        string gpcRefused = await FetchAsync("/no-consent-code", gpc: true);

        Assert.DoesNotContain("one-time code", gpcRefused, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("action=\"/_dl/consent\"", gpcRefused, StringComparison.Ordinal);
        Assert.Empty(_factory.ClaimCodes.Records);
    }

    [Fact]
    public async Task Interstitial_WhenTheCodeCannotBeStored_ShowsNoCode()
    {
        Seed("store-down", ConsentMode.Full);
        _factory.ClaimCodes.Fail = true;

        string page = await FetchAsync("/store-down?dl_consent=all");

        Assert.DoesNotContain("one-time code", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Interstitial_WhenTheCodeIsLiveForAnotherClick_ShowsAFreshlyDrawnOne()
    {
        Seed("collision", ConsentMode.Full);
        _factory.ClaimCodes.Collisions = 1;

        string page = await FetchAsync("/collision?dl_consent=all");

        ClaimCodeRecord refused = Assert.Single(_factory.ClaimCodes.Refused);
        ClaimCodeRecord stored = Assert.Single(_factory.ClaimCodes.Records);
        ClaimCodeGenerator generator = _factory.Services.GetRequiredService<ClaimCodeGenerator>();
        string shown = ShownCode(page);

        Assert.Equal(stored.CodeHash, generator.HashOf(shown));
        Assert.NotEqual(refused.CodeHash, generator.HashOf(shown));
    }

    [Fact]
    public async Task Interstitial_WhenEveryDrawnCodeIsLive_ShowsNoCode()
    {
        Seed("all-taken", ConsentMode.Full);
        _factory.ClaimCodes.Collisions = int.MaxValue;

        string page = await FetchAsync("/all-taken?dl_consent=all");

        Assert.Equal(3, _factory.ClaimCodes.Refused.Count);
        Assert.Empty(_factory.ClaimCodes.Records);
        Assert.DoesNotContain("one-time code", page, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Kyberware:Edge:ClaimCode:Enabled")]
    [InlineData("Kyberware:Edge:Interstitial:ShowClaimCode")]
    public async Task Interstitial_WhenTheCodeWouldNotBeShown_StoresNone(string switchKey)
    {
        _factory.Overrides[switchKey] = "false";
        Seed("switched-off", ConsentMode.Full);

        string page = await FetchAsync("/switched-off?dl_consent=all");

        Assert.DoesNotContain("one-time code", page, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_factory.ClaimCodes.Records);
        Assert.Empty(_factory.ClaimCodes.Refused);
    }

    [Fact]
    public async Task Interstitial_StoresAndStatesTheConfiguredLifetime()
    {
        _factory.Overrides["Kyberware:Edge:ClaimCode:TtlMinutes"] = "15";
        Seed("short-lived", ConsentMode.Full);

        string page = await FetchAsync("/short-lived?dl_consent=all");

        ClaimCodeRecord record = Assert.Single(_factory.ClaimCodes.Records);
        Assert.Equal(TimeSpan.FromMinutes(15), record.ExpiresAt - record.CreatedAt);
        Assert.Contains("valid for 15 minutes", page, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose() => _factory.Dispose();

    private static string ShownCode(string page)
    {
        const string marker = "<span class=\"kyberware-code\"";

        int start = page.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "Expected a claim code on the page.");

        start = page.IndexOf('>', start) + 1;

        return page[start..page.IndexOf('<', start)];
    }

    private void Seed(string slug, ConsentMode mode) =>
        _factory.Links.Add(
            FakeDomainConfigStore.KnownHost,
            FakeLinkStore.InterstitialLink(slug, "https://www.example.com/promo", StoreUrl) with
            {
                TenantConsentMode = mode,
            });

    private async Task<string> FetchAsync(string path, bool gpc = false)
    {
        using HttpClient client = _factory.CreateClientFrom("198.51.100.17");
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("User-Agent", IosSafari);
        request.Headers.TryAddWithoutValidation("Accept-Language", "en");

        if (gpc)
        {
            request.Headers.TryAddWithoutValidation("Sec-GPC", "1");
        }

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }
}
