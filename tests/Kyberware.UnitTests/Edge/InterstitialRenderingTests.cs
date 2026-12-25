using System.Collections.ObjectModel;
using System.Net;

using Kyberware.Domain.Clients;
using Kyberware.Domain.Links;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Edge.Rendering;
using Kyberware.Edge.Resolution;

using Microsoft.AspNetCore.Http;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The interstitial is the one page in the engine that renders attacker-influenced text: Open Graph
/// metadata comes from whoever created the link, and the target URL can carry whatever a campaign
/// put in it. Two defences have to hold together — every value is HTML encoded on the way
/// out, and the Content-Security-Policy admits no inline script — because either one alone
/// fails to an author who controls the other.
/// </summary>
public sealed class InterstitialRenderingTests
{
    private const string HostileTitle = "<script>alert(1)</script>";

    private const string HostileDescription = "\" onmouseover=\"alert(2)\" x=\"";

    private static readonly DateTimeOffset Now = new(2026, 7, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OgPreview_AllowsTheOriginOfItsOwnImage_AndNoOther()
    {
        LinkSnapshot link = Link(og: new OgMeta
        {
            Title = "Autumn",
            ImageUrl = "https://cdn.example/promo/image.png?v=2",
        });

        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.OgPreview(link, domain: null, canonicalUrl: "https://go.example/abc"));

        // The preview is the one page that shows a picture from outside the deployment, and the
        // policy names where it comes from: the origin, not the path it was fetched by and not the
        // scheme it happens to use. A page that referenced no image would carry none of this.
        Assert.Contains("img-src 'self' https://cdn.example;", page.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("https:;", page.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("promo/image.png", page.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStatusPage_ReferencesNoImage_AndItsPolicySaysSo()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.NotFound());

        Assert.Contains("img-src 'self';", page.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OgPreview_HostileOpenGraphMetadata_IsEncoded()
    {
        LinkSnapshot link = Link(og: new OgMeta
        {
            Title = HostileTitle,
            Description = HostileDescription,
            ImageUrl = "https://cdn.example/image.png",
            SiteName = "<b>Example</b>",
        });

        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.OgPreview(link, domain: null, canonicalUrl: "https://go.example/abc"));

        Assert.Equal(StatusCodes.Status200OK, page.Status);

        // The script element never reaches the document as markup.
        Assert.DoesNotContain(HostileTitle, page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert", page.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", page.Html, StringComparison.Ordinal);

        // Neither does an attribute-breaking quote inside a meta content value.
        Assert.DoesNotContain("onmouseover=\"alert(2)\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("&quot;", page.Html, StringComparison.Ordinal);

        Assert.DoesNotContain("<b>Example</b>", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OgPreview_HostileMetadata_StillProducesTheOpenGraphTagsACrawlerNeeds()
    {
        LinkSnapshot link = Link(og: new OgMeta { Title = HostileTitle, Description = "Safe enough." });

        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.OgPreview(link, domain: null, canonicalUrl: "https://go.example/abc"));

        // The answer is a real Open Graph document, not an empty page.
        Assert.Contains("<meta property=\"og:title\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:description\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:url\" content=\"https://go.example/abc\">", page.Html, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"twitter:card\"", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_HostileQueryValueInTheTarget_IsEncodedInTheHref()
    {
        // A query value that survived into the outgoing URL. The anchor must not be able to escape
        // its own attribute.
        const string hostileTarget = "https://shop.example/p?q=%22%3E%3Cscript%3Ealert(3)%3C/script%3E&utm=1";

        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            hostileTarget,
            deeplinkUrl: null));

        Assert.DoesNotContain("<script>alert(3)", page.Html, StringComparison.Ordinal);
        Assert.Contains("&amp;utm=1", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_ContainsARealAnchorToTheTarget()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: "myapp://shop/summer"));

        // A person in an in-app browser has to be able to leave by tapping something. That "something"
        // has to be an anchor with a real href: a button wired up in script does not survive a strict
        // policy, and does not survive script being off at all.
        Assert.Contains("<a class=\"kyberware-btn\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://shop.example/summer\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("href=\"myapp://shop/summer\"", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_DeeplinkThatIsNotAnAllowedScheme_IsDropped()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: "javascript:alert(1)"));

        Assert.DoesNotContain("javascript:", page.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://shop.example/summer\"", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_ContentSecurityPolicy_AdmitsNoInlineScript()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: null));

        string csp = page.ContentSecurityPolicy;

        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unsafe-hashes", csp, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("form-action 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("base-uri 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'nonce-", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_WithDeferredConsentToken_RendersZeroJsPostFormAndAllowsSelfFormAction()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://apps.apple.com/app/id123",
            deeplinkUrl: "myapp://shop/summer",
            domain: null,
            claimCode: null,
            consentToken: "kybt.Ed25519.k1.payload.sig"));

        Assert.Contains("form-action 'self';", page.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Contains("<form method=\"post\" action=\"/_dl/consent\">", page.Html, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"token\" value=\"kybt.Ed25519.k1.payload.sig\">", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kyberware-delay", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_ShowingAClaimCode_KeepsTheStoreAnchorButDoesNotLeaveOnItsOwn()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            IosBrowserClient(),
            "https://apps.apple.com/app/id123",
            deeplinkUrl: "myapp://shop/summer",
            claimCode: "ACDEFG"));

        // Mobile Safari would otherwise get the 1.2 second redirect, and the user would land in the App
        // Store before reading the code the page exists to show.
        Assert.Contains(">ACDEFG</span>", page.Html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://apps.apple.com/app/id123\"", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kyberware-delay", page.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_InABrowserWithoutAClaimCode_KeepsTheTimedRedirect()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            IosBrowserClient(),
            "https://apps.apple.com/app/id123",
            deeplinkUrl: "myapp://shop/summer"));

        Assert.Contains("data-kyberware-delay=\"1200\"", page.Html, StringComparison.Ordinal);
        Assert.Contains("<script", page.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_StatesTheLifetimeTheClaimCodeWasStoredWith()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            IosBrowserClient(),
            "https://apps.apple.com/app/id123",
            deeplinkUrl: null,
            claimCode: "ACDEFG",
            claimCodeTtlMinutes: 15));

        Assert.Contains(
            "The code is valid for 15 minutes and can be used once.",
            WebUtility.HtmlDecode(page.Html),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interstitial_EveryScriptElementCarriesTheNonceFromTheHeader()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: null));

        string nonce = NonceOf(page.ContentSecurityPolicy);

        Assert.False(string.IsNullOrEmpty(nonce));

        foreach (int index in ScriptElementOffsets(page.Html))
        {
            string element = page.Html[index..page.Html.IndexOf('>', index)];

            Assert.Contains("nonce=\"" + nonce + "\"", element, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Interstitial_NonceIsFreshOnEveryResponse()
    {
        static Task<RenderedPage> RenderOnce() => RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: null));

        RenderedPage first = await RenderOnce();
        RenderedPage second = await RenderOnce();

        // A reused nonce is the same as no nonce at all.
        Assert.NotEqual(NonceOf(first.ContentSecurityPolicy), NonceOf(second.ContentSecurityPolicy));
    }

    [Fact]
    public async Task Interstitial_CarriesTheHardeningHeadersAndIsNotCached()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Page(
            Link(),
            WebDecision(),
            MobileClient(),
            "https://shop.example/summer",
            deeplinkUrl: null));

        Assert.Equal("nosniff", page.Headers.XContentTypeOptions.ToString());
        Assert.Equal("DENY", page.Headers.XFrameOptions.ToString());
        Assert.Equal("no-referrer", page.Headers["Referrer-Policy"].ToString());
        Assert.Equal("no-store", page.Headers.CacheControl.ToString());
    }

    [Fact]
    public void NonDocumentResponses_CarryAPolicyWithoutInlineScript()
    {
        string csp = SecurityHeadersMiddleware.NonDocumentContentSecurityPolicy;

        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Equal("no-referrer", SecurityHeadersMiddleware.ReferrerPolicy);
    }

    /// <summary>
    /// A slug that never existed and a slug whose link belongs to somebody else
    /// have to be indistinguishable, so the 404 document may not vary with anything about the link
    /// that was asked for.
    /// </summary>
    [Fact]
    public async Task NotFound_IsTheSameDocumentWhateverWasAskedFor()
    {
        RenderedPage missing = await RenderedPage.RenderAsync(InterstitialResults.NotFound());
        RenderedPage foreign = await RenderedPage.RenderAsync(InterstitialResults.NotFound());
        RenderedPage inactive = await RenderedPage.RenderAsync(InterstitialResults.NotFound());

        Assert.Equal(StatusCodes.Status404NotFound, missing.Status);

        // Identical apart from the per-response nonce, which is fixed length and independent of what
        // was asked for — so there is no content oracle and no length oracle either.
        Assert.Equal(missing.HtmlWithoutNonces, foreign.HtmlWithoutNonces);
        Assert.Equal(missing.HtmlWithoutNonces, inactive.HtmlWithoutNonces);
        Assert.Equal(missing.Body.Length, foreign.Body.Length);
        Assert.Equal(missing.Body.Length, inactive.Body.Length);
        Assert.Equal(missing.Headers.ContentLength, foreign.Headers.ContentLength);
    }

    [Fact]
    public async Task NotFound_NamesNeitherTheSlugNorTheReason()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.NotFound());

        foreach (string leak in new[] { "quarantine", "expired", "inactive", "tenant", "abc123" })
        {
            Assert.DoesNotContain(leak, page.Html, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Gone_IsAnExplainedPageRatherThanARedirect()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.Gone());

        Assert.Equal(StatusCodes.Status410Gone, page.Status);
        Assert.Empty(page.Headers.Location.ToString());
        Assert.NotEmpty(page.Body);
    }

    /// <summary>
    /// A blocking rule is a geo block, a time window or a kill switch the owner set up. Its page shares
    /// the 410 with the quarantine page and nothing else: no abuse report, no appeal, no legal note,
    /// and no redirect.
    /// </summary>
    [Fact]
    public async Task Blocked_IsANeutralPageDistinctFromTheQuarantinePage()
    {
        RenderedPage blocked = await RenderedPage.RenderAsync(InterstitialResults.Blocked());
        RenderedPage gone = await RenderedPage.RenderAsync(InterstitialResults.Gone());

        Assert.Equal(StatusCodes.Status410Gone, blocked.Status);
        Assert.Empty(blocked.Headers.Location.ToString());
        Assert.Equal("no-store", blocked.Headers.CacheControl.ToString());
        Assert.Contains("kyberware-page-blocked", blocked.Html, StringComparison.Ordinal);
        Assert.Contains("noindex", blocked.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", blocked.Html, StringComparison.Ordinal);

        PageStrings strings = PageStrings.English;
        string blockedText = WebUtility.HtmlDecode(blocked.Html);
        string goneText = WebUtility.HtmlDecode(gone.Html);

        Assert.Contains(strings.BlockedHeading, blockedText, StringComparison.Ordinal);
        Assert.Contains(strings.BlockedBody, blockedText, StringComparison.Ordinal);

        foreach (string quarantineCopy in new[]
                 {
                     strings.GoneHeading, strings.GoneBody, strings.GoneAppealHeading, strings.GoneLegalNote,
                 })
        {
            Assert.Contains(quarantineCopy, goneText, StringComparison.Ordinal);
            Assert.DoesNotContain(quarantineCopy, blockedText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TooManyRequests_CarriesRetryAfter()
    {
        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.TooManyRequests(domain: null, TimeSpan.FromMinutes(15)));

        Assert.Equal(StatusCodes.Status429TooManyRequests, page.Status);
        Assert.Equal("900", page.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Pages_AreServedAsUtf8Html()
    {
        RenderedPage page = await RenderedPage.RenderAsync(InterstitialResults.NotFound());

        Assert.Equal(page.Body.Length, page.Headers.ContentLength);
        Assert.Contains("text/html", page.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("charset=utf-8", page.Headers.ContentType.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The pages a person reads, in every language.</summary>
    public static TheoryData<string, string> PagesInEveryLanguage()
    {
        TheoryData<string, string> rows = [];

        foreach (string page in new[] { "interstitial", "consent", "claim-code", "notfound", "gone", "blocked", "throttled" })
        {
            foreach (PageStrings strings in PageLanguage.All)
            {
                rows.Add(page, strings.LanguageTag);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(PagesInEveryLanguage))]
    public async Task Page_IsInTheLanguageOfTheRequestAndSaysSo(string name, string tag)
    {
        (IResult result, string[] texts) = PageAndTexts(name, StringsOf(tag));

        RenderedPage page = await RenderedPage.RenderAsync(result, acceptLanguage: tag + "-XX," + tag + ";q=0.9");

        string text = WebUtility.HtmlDecode(page.Html);

        Assert.Contains("<html lang=\"" + tag + "\" dir=\"ltr\">", page.Html, StringComparison.Ordinal);
        Assert.Equal(tag, page.Headers.ContentLanguage.ToString());
        Assert.Equal("Accept-Language", page.Headers.Vary.ToString());
        Assert.Equal("no-store", page.Headers.CacheControl.ToString());
        Assert.Equal(page.Body.Length, page.Headers.ContentLength);

        // A browser that knows this header can repeat the GET in another language: a second click.
        Assert.False(page.Headers.ContainsKey("Avail-Language"));

        foreach (string expected in texts)
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        // The encoder writes every letter outside ASCII as a character reference, so no charset guess of
        // a webview can damage the text.
        Assert.True(System.Text.Ascii.IsValid(page.Body));

        // Nothing of the default language is left on a translated page, except a word both languages have.
        foreach (string english in PageAndTexts(name, PageStrings.English).Texts.Except(texts))
        {
            Assert.DoesNotContain(english, text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The labels that depend on the store, on the settings of the operator, or on a limiter that reports
    /// no wait. No page of the test above has them.
    /// </summary>
    [Theory]
    [MemberData(nameof(PageStringsTests.Tags), MemberType = typeof(PageStringsTests))]
    public async Task ALabelOfAStoreOrOfTheOperator_IsInTheLanguageOfTheRequest(string tag)
    {
        PageStrings strings = StringsOf(tag);

        InterstitialOptions links = new()
        {
            AppealUrl = "https://operator.example/appeal",
            SupportUrl = "https://operator.example/support",
            PrivacyUrl = "https://operator.example/privacy",
        };

        InterstitialOptions mailbox = new() { AppealEmail = "abuse@operator.example" };

        static IResult Fallback(string url, DecisionKind kind = DecisionKind.Interstitial) => InterstitialResults.Page(
            Link(), WebDecision() with { Kind = kind }, MobileClient(), url, deeplinkUrl: null);

        (IResult Page, InterstitialOptions? Options, string[] Labels)[] pages =
        [
            (Fallback("https://play.google.com/store/apps/details?id=app"), null, [strings.ContinueToGooglePlay]),
            (Fallback("https://store.example/app", DecisionKind.Store), null, [strings.ContinueToStore]),
            (Fallback("https://shop.example/summer"), null, [strings.ContinueToWebsite]),
            (InterstitialResults.Gone(), links, [strings.GoneAppealFormLabel, strings.SupportLabel, strings.PrivacyLabel]),
            (InterstitialResults.Gone(), mailbox, [strings.GoneAppealEmailLabel]),
            (InterstitialResults.TooManyRequests(), null, [strings.TooManyRetryGeneric]),
        ];

        foreach ((IResult result, InterstitialOptions? options, string[] labels) in pages)
        {
            RenderedPage page = await RenderedPage.RenderAsync(result, tag, options);

            foreach (string label in labels)
            {
                Assert.Contains(">" + label + "<", WebUtility.HtmlDecode(page.Html), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task Page_WithARepeatedHeader_ReadsItAsOneList()
    {
        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.NotFound(),
            new Microsoft.Extensions.Primitives.StringValues(["fr", "en;q=0.5", "sk;q=0.6"]));

        Assert.Equal("sk", page.Headers.ContentLanguage.ToString());
    }

    [Fact]
    public async Task OgPreview_IsTheSameDocumentInEveryLanguage()
    {
        LinkSnapshot link = Link();

        RenderedPage plain = await RenderedPage.RenderAsync(InterstitialResults.OgPreview(link));
        RenderedPage slovak = await RenderedPage.RenderAsync(InterstitialResults.OgPreview(link), acceptLanguage: "sk");

        // The card is shown to other people than the one whose device fetched it.
        Assert.Equal(plain.HtmlWithoutNonces, slovak.HtmlWithoutNonces);
        Assert.Contains(">Continue</a>", slovak.Html, StringComparison.Ordinal);
        Assert.Empty(slovak.Headers.ContentLanguage.ToString());
        Assert.Empty(slovak.Headers.Vary.ToString());
    }

    /// <summary>
    /// The browser refuses an inline script or style whose nonce is not in the policy, and a longer text
    /// must not change that.
    /// </summary>
    [Fact]
    public async Task ATranslatedPage_KeepsThePolicyOfTheEnglishOne()
    {
        static IResult Page() => InterstitialResults.Page(
            Link(), WebDecision(), IosBrowserClient(), "https://shop.example/summer", deeplinkUrl: "myapp://shop/summer");

        RenderedPage english = await RenderedPage.RenderAsync(Page());
        RenderedPage german = await RenderedPage.RenderAsync(Page(), acceptLanguage: "de");

        static string Masked(RenderedPage page) =>
            page.ContentSecurityPolicy.Replace(NonceOf(page.ContentSecurityPolicy), "X", StringComparison.Ordinal);

        Assert.Equal(Masked(english), Masked(german));

        // Both texts of the script are attributes, so the script itself is the same in every language.
        Assert.Contains("data-kyberware-running=\"Wenn nichts passiert", german.Html, StringComparison.Ordinal);
        Assert.Contains(PageScripts.AutoRedirect, german.Html, StringComparison.Ordinal);
    }

    private static PageStrings StringsOf(string tag) =>
        PageLanguage.All.ToArray().Single(strings => strings.LanguageTag == tag);

    private static (IResult Result, string[] Texts) PageAndTexts(string name, PageStrings strings)
    {
        static IResult Interstitial(string? claimCode = null, string? consentToken = null) => InterstitialResults.Page(
            Link(),
            WebDecision(),
            IosBrowserClient(),
            "https://apps.apple.com/app/id123",
            deeplinkUrl: "myapp://shop/summer",
            claimCode: claimCode,
            consentToken: consentToken,
            claimCodeTtlMinutes: 15);

        return name switch
        {
            "interstitial" => (Interstitial(),
            [
                strings.InterstitialHeading, strings.InterstitialLede, strings.OpenInApp, strings.ContinueToAppStore,
                strings.DestinationLabel, strings.CountdownRunning, strings.CountdownStopped, strings.StopAutoRedirect,
            ]),
            "consent" => (Interstitial(consentToken: "kybt.Ed25519.k1.payload.sig"),
                [strings.ConsentPromptHeading, strings.ConsentPromptBody, strings.ConsentPromptSubmit]),
            "claim-code" => (Interstitial(claimCode: "ACDEFG"),
            [
                strings.ClaimCodeHeading, strings.ClaimCodeLede, strings.ClaimCodeAccessiblePrefix + ": A C D E F G",
                strings.ClaimCodeNoteFormat.Replace("{0}", "15", StringComparison.Ordinal),
            ]),
            "notfound" => (InterstitialResults.NotFound(),
                [strings.NotFoundDocumentTitle, strings.NotFoundHeading, strings.NotFoundBody, strings.NotFoundHint]),
            "gone" => (InterstitialResults.Gone(),
            [
                strings.GoneDocumentTitle, strings.GoneHeading, strings.GoneBody, strings.GoneRetention,
                strings.GoneAppealHeading, strings.GoneAppealBody, strings.GoneAppealUnconfigured, strings.GoneLegalNote,
            ]),
            "blocked" => (InterstitialResults.Blocked(),
                [strings.BlockedDocumentTitle, strings.BlockedHeading, strings.BlockedBody, strings.BlockedHint]),
            "throttled" => (InterstitialResults.TooManyRequests(domain: null, TimeSpan.FromMinutes(15)),
            [
                strings.TooManyHeading, strings.TooManyBody,
                strings.TooManyRetryAfterFormat.Replace("{0}", "900", StringComparison.Ordinal),
            ]),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    private static IEnumerable<int> ScriptElementOffsets(string html)
    {
        int index = html.IndexOf("<script", StringComparison.Ordinal);

        while (index >= 0)
        {
            yield return index;
            index = html.IndexOf("<script", index + 1, StringComparison.Ordinal);
        }
    }

    private static string NonceOf(string csp)
    {
        const string marker = "script-src 'nonce-";

        int start = csp.IndexOf(marker, StringComparison.Ordinal);

        if (start < 0)
        {
            return string.Empty;
        }

        start += marker.Length;
        int end = csp.IndexOf('\'', start);

        return end < 0 ? string.Empty : csp[start..end];
    }

    private static LinkSnapshot Link(OgMeta? og = null) => new()
    {
        Id = 1,
        TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        DomainId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Slug = "abc123",
        TargetUrl = "https://shop.example/summer",
        RoutingRules = [],
        Og = og ?? OgMeta.Empty,
        Utm = ReadOnlyDictionary<string, string>.Empty,
        IsActive = true,
        TenantConsentMode = ConsentMode.Full,
        IosCustomScheme = "myapp",
        AndroidCustomScheme = "myapp",
    };

    private static RoutingDecision WebDecision() => new()
    {
        Kind = DecisionKind.Interstitial,
        MatchedRuleId = "default",
        Action = RoutingActionKind.Web,
        WebUrl = "https://shop.example/summer",
        Interstitial = InterstitialMode.Always,
    };

    private static ClientContext MobileClient() => new()
    {
        Platform = Platform.Ios,
        DeviceClass = DeviceClass.Phone,
        Channel = ClientChannel.InAppInstagram,
        Language = "en",
        ReceivedAt = Now,
    };

    private static ClientContext IosBrowserClient() => new()
    {
        Platform = Platform.Ios,
        DeviceClass = DeviceClass.Phone,
        Channel = ClientChannel.Browser,
        Language = "en",
        ReceivedAt = Now,
    };

    [Fact]
    public async Task OgPreview_ImageUrlWithUserInfo_IsExcludedFromImageAndPolicy()
    {
        LinkSnapshot link = Link(og: new OgMeta
        {
            Title = "Sale",
            ImageUrl = "https://user:secret@cdn.example/logo.png",
        });

        RenderedPage page = await RenderedPage.RenderAsync(
            InterstitialResults.OgPreview(link, domain: null, canonicalUrl: "https://go.example/abc"));

        Assert.Contains("img-src 'self';", page.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("user:secret", page.Html, StringComparison.Ordinal);
    }

}
