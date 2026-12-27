using System.Text;

using Kyberware.Domain.Attribution;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Resolution;

namespace Kyberware.Edge.Rendering;

/// <summary>
/// The interstitial page: HTTP 200 HTML whose primary action is a real <c>&lt;a&gt;</c> element.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why an anchor and not a redirect.</b> Inside the Facebook, Instagram and TikTok webviews the
/// operating system only hands a Universal Link or an App Link to the installed application on a
/// genuine tap of an anchor. A scripted <c>window.location</c> is not a user gesture on iOS, so a page
/// that navigates on its own reaches the store — or nothing — and never the app. Everything
/// else on this page is arranged around that one element: the anchor is written first, it is a real
/// link with a real <c>href</c>, it is reachable by keyboard, and it works with scripting disabled.
/// </para>
/// <para>
/// <b>What is untrusted here.</b> The branding, the link's own title and every URL. The URLs are
/// filtered by <see cref="SafeUrl"/> before they reach an attribute, because HTML encoding does not
/// disarm a <c>javascript:</c> URL; the text is encoded by <see cref="HtmlBuilder"/>; and the response
/// carries a policy with no <c>unsafe-inline</c>, so even a successful injection has no script source to
/// execute from.
/// </para>
/// <para>
/// <b>Accessibility.</b> One <c>h1</c>, a <c>main</c> landmark and a <c>contentinfo</c>
/// footer; the anchors are ordinary links with a visible focus ring drawn as an outline so it survives
/// forced-colours mode; the automatic redirect is announced through a <c>status</c> live region and is
/// cancelled by the first keypress, pointer press or focus change, which is what makes a 1.2 second
/// delay compatible with success criterion 2.2.1; nothing traps focus, because there is nothing on the
/// page but links, one button and text.
/// </para>
/// </remarks>
internal sealed class InterstitialPageResult : HtmlPageResult
{
    /// <summary>Longest destination string shown to the user before it is shortened.</summary>
    private const int MaxDisplayLength = 96;

    private readonly string? _deeplinkUrl;
    private readonly string _fallbackUrl;
    private readonly FallbackTarget _fallbackTarget;
    private readonly string _displayTarget;
    private readonly DomainRuntimeConfig? _domain;
    private readonly string? _claimCode;
    private readonly int _claimCodeTtlMinutes;
    private readonly string? _consentToken;
    private readonly bool _isInAppWebView;

    /// <summary>Creates the result.</summary>
    /// <param name="deeplinkUrl">
    /// The deep link the primary anchor carries, already filtered by
    /// <see cref="SafeUrl.Deeplink(string?, ReadOnlySpan{string?})"/>, or <see langword="null"/> when the
    /// link has no in-app target. When it is absent the fallback anchor becomes the primary action.
    /// </param>
    /// <param name="fallbackUrl">The store or web URL, already filtered by <see cref="SafeUrl.Web(string?)"/>.</param>
    /// <param name="fallbackTarget">What the fallback leads to; selects the anchor's label.</param>
    /// <param name="client">The classified client, supplying the channel.</param>
    /// <param name="domain">The link domain's runtime configuration, when the host is known.</param>
    /// <param name="claimCode">The one-time code issued for this click, or <see langword="null"/>.</param>
    /// <param name="consentToken">Single-use signed form token for deferred attribution opt-in, or <see langword="null"/>.</param>
    /// <param name="claimCodeTtlMinutes">How long <paramref name="claimCode"/> stays redeemable, which the page states.</param>
    internal InterstitialPageResult(
        string? deeplinkUrl,
        string fallbackUrl,
        FallbackTarget fallbackTarget,
        ClientContext client,
        DomainRuntimeConfig? domain,
        string? claimCode,
        string? consentToken = null,
        int claimCodeTtlMinutes = EdgeClaimCodeOptions.DefaultTtlMinutes)
    {
        ArgumentException.ThrowIfNullOrEmpty(fallbackUrl);
        ArgumentNullException.ThrowIfNull(client);

        _deeplinkUrl = deeplinkUrl;
        _fallbackUrl = fallbackUrl;
        _fallbackTarget = fallbackTarget;
        _displayTarget = Shorten(fallbackUrl);
        _domain = domain;
        _claimCode = ClaimCode.IsWellFormed(claimCode) ? claimCode : null;
        _claimCodeTtlMinutes = claimCodeTtlMinutes;
        _consentToken = string.IsNullOrWhiteSpace(consentToken) ? null : consentToken;

        // ClientChannel numbers in-app browsers 10..19 and documents that grouping as stable. It is
        // the one client property this page changes its behaviour for.
        _isInAppWebView = (int)client.Channel is >= 10 and <= 19;
    }

    /// <inheritdoc />
    protected override int StatusCode => StatusCodes.Status200OK;

    /// <inheritdoc />
    protected override string FormAction => _consentToken is not null ? "'self'" : "'none'";

    /// <summary>
    /// Serves the ordinary 302 instead of a page when the operator switched the interstitial off.
    /// </summary>
    /// <param name="httpContext">The request.</param>
    /// <returns>A task that completes when the response has been written.</returns>
    /// <remarks>
    /// <c>Kyberware:Edge:Interstitial:Enabled</c> is a kill switch, and honouring it here rather than in the
    /// resolve pipeline means it cannot be honoured in one code path and forgotten in another. The
    /// redirect is <c>permanent: false</c>, as every link redirect is and must be.
    /// </remarks>
    public override Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (ResolveOptions(httpContext).Enabled)
        {
            return base.ExecuteAsync(httpContext);
        }

        // The resolver keeps each of its redirects out of every cache, but it takes this answer for a page.
        // The address is just as personal: the click identifier of one visitor, the store of one device.
        httpContext.Response.Headers.CacheControl = CacheControl;

        return Results.Redirect(_fallbackUrl, permanent: false).ExecuteAsync(httpContext);
    }

    /// <inheritdoc />
    protected override string Render(string nonce, PageStrings strings, InterstitialOptions options)
    {
        ArgumentNullException.ThrowIfNull(strings);

        PageBranding branding = ResolveBranding(options, _domain);

        // The automatic redirect is suppressed inside an in-app webview on purpose. There the whole
        // point of the page is the tap on the deep link anchor, and navigating away from under the user
        // after 1.2 seconds would remove the only interaction that can open the application.
        // It is also suppressed when a deferred-consent opt-in form is shown so the visitor has time
        // to grant attribution before leaving the interstitial, and when a claim code is shown: the code
        // is only worth anything if the user has read it before the store opens, and a page that leaves
        // after 1.2 seconds takes the code with it. The store anchor stays either way.
        string? claimCode = options.ShowClaimCode ? _claimCode : null;
        int delayMs = _isInAppWebView || _consentToken is not null || claimCode is not null ? 0 : options.AutoRedirectMilliseconds;
        bool autoRedirect = delayMs > 0;

        HtmlBuilder html = new();

        PageChrome.OpenDocument(
            html,
            nonce,
            strings,
            branding,
            strings.InterstitialDocumentTitle,
            "kyberware-page-interstitial",
            head: PageChrome.NoIndex);

        html.Raw("<h1 class=\"kyberware-title\">").Text(strings.InterstitialHeading).Raw("</h1>\n")
            .Raw("<p class=\"kyberware-lede\">").Text(strings.InterstitialLede).Raw("</p>\n");

        WriteDestination(html, strings);
        WriteActions(html, strings, autoRedirect ? delayMs : null);

        if (autoRedirect)
        {
            WriteAutoRedirectControls(html, strings);
        }

        if (claimCode is not null)
        {
            WriteClaimCode(html, strings, claimCode, _claimCodeTtlMinutes);
        }

        if (_consentToken is not null)
        {
            WriteConsentPrompt(html, strings, _consentToken);
        }

        PageChrome.CloseDocument(
            html,
            strings,
            branding,
            autoRedirect ? nonce : null,
            autoRedirect ? PageScripts.AutoRedirect : null);

        return html.ToString();
    }

    /// <summary>Writes the block that names where the fallback leads.</summary>
    private void WriteDestination(HtmlBuilder html, PageStrings strings) =>
        html.Raw("<p class=\"kyberware-target\"><span class=\"kyberware-target-label\">")
            .Text(strings.DestinationLabel)
            .Raw("</span><span class=\"kyberware-target-url\">")
            .Text(_displayTarget)
            .Raw("</span></p>\n");

    /// <summary>
    /// Writes the anchors. The deep link comes first in the document, so it is first for a screen reader
    /// and first in the tab order.
    /// </summary>
    /// <param name="html">The writer.</param>
    /// <param name="strings">The resolved copy.</param>
    /// <param name="delayMs">The automatic redirect delay, or <see langword="null"/> when there is none.</param>
    private void WriteActions(HtmlBuilder html, PageStrings strings, int? delayMs)
    {
        html.Raw("<div class=\"kyberware-actions\">\n");

        if (_deeplinkUrl is not null)
        {
            html.Raw("<a class=\"kyberware-btn\" id=\"kyberware-open\" rel=\"nofollow noopener\"")
                .Attribute("href", _deeplinkUrl)
                .Raw(">")
                .Text(strings.OpenInApp)
                .Raw("</a>\n");
        }

        // Primary styling when there is no deep link: the page must never present two secondary
        // actions and no primary one.
        html.Raw(_deeplinkUrl is null
            ? "<a class=\"kyberware-btn\" id=\"" + PageScripts.ContinueId + "\" rel=\"nofollow noopener noreferrer\""
            : "<a class=\"kyberware-btn kyberware-btn-secondary\" id=\"" + PageScripts.ContinueId + "\" rel=\"nofollow noopener noreferrer\"");

        html.Attribute("href", _fallbackUrl);

        if (delayMs is { } delay)
        {
            html.Attribute(PageScripts.DelayAttribute, delay.ToString(CultureInfo.InvariantCulture));
        }

        html.Raw(">")
            .Text(FallbackLabel(strings))
            .Raw("</a>\n")
            .Raw("</div>\n");
    }

    /// <summary>
    /// Writes the live region and the cancel button. Both are inert without scripting: the region is
    /// empty and the button is hidden, so a page with scripting disabled shows neither a promise it
    /// cannot keep nor a control that does nothing.
    /// </summary>
    private static void WriteAutoRedirectControls(HtmlBuilder html, PageStrings strings)
    {
        html.Raw("<p class=\"kyberware-status\" id=\"" + PageScripts.StatusId + "\" role=\"status\"")
            .Attribute(PageScripts.RunningTextAttribute, strings.CountdownRunning)
            .Attribute(PageScripts.StoppedTextAttribute, strings.CountdownStopped)
            .Raw("></p>\n")
            .Raw("<p><button type=\"button\" class=\"kyberware-btn kyberware-btn-quiet\" id=\"" + PageScripts.StopId + "\" hidden>")
            .Text(strings.StopAutoRedirect)
            .Raw("</button></p>\n");
    }

    /// <summary>
    /// Writes the claim code block, the deterministic deferred deep link path on iOS.
    /// </summary>
    /// <remarks>
    /// The code is repeated in an <c>aria-label</c> with the characters separated by spaces, because a
    /// screen reader reading <c>AC4KMP</c> as a word is a code the user cannot transcribe. The visible
    /// text stays unspaced so it can be copied. The lifetime stated under it is the one the code was
    /// stored with, so the page cannot promise more time than the app will honour.
    /// </remarks>
    private static void WriteClaimCode(HtmlBuilder html, PageStrings strings, string code, int ttlMinutes)
    {
        html.Raw("<section class=\"kyberware-claim\" aria-labelledby=\"kyberware-claim-title\">\n")
            .Raw("<h2 class=\"kyberware-claim-title\" id=\"kyberware-claim-title\">")
            .Text(strings.ClaimCodeHeading)
            .Raw("</h2>\n")
            .Raw("<p>")
            .Text(strings.ClaimCodeLede)
            .Raw("</p>\n")
            .Raw("<p><span class=\"kyberware-code\"")
            .Attribute("aria-label", SpellOut(strings.ClaimCodeAccessiblePrefix, code))
            .Raw(">")
            .Text(code)
            .Raw("</span></p>\n")
            .Raw("<p class=\"kyberware-claim-note\">")
            .Text(string.Format(
                CultureInfo.InvariantCulture,
                strings.ClaimCodeNoteFormat,
                ttlMinutes.ToString(CultureInfo.InvariantCulture)))
            .Raw("</p>\n")
            .Raw("</section>\n");
    }

    /// <summary>
    /// Writes the zero-JavaScript deferred attribution opt-in form for <c>full</c> consent domains
    /// when no prior consent signal was presented.
    /// </summary>
    private static void WriteConsentPrompt(HtmlBuilder html, PageStrings strings, string consentToken)
    {
        html.Raw("<section class=\"kyberware-claim\" aria-labelledby=\"kyberware-consent-title\">\n")
            .Raw("<h2 class=\"kyberware-claim-title\" id=\"kyberware-consent-title\">")
            .Text(strings.ConsentPromptHeading)
            .Raw("</h2>\n")
            .Raw("<p>")
            .Text(strings.ConsentPromptBody)
            .Raw("</p>\n")
            .Raw("<form method=\"post\"")
            .Attribute("action", ResolveEndpointExtensions.ConsentRoutePattern)
            .Raw(">\n")
            .Raw("<input type=\"hidden\" name=\"token\"")
            .Attribute("value", consentToken)
            .Raw(">\n")
            .Raw("<button type=\"submit\" class=\"kyberware-btn kyberware-btn-secondary\">")
            .Text(strings.ConsentPromptSubmit)
            .Raw("</button>\n")
            .Raw("</form>\n")
            .Raw("</section>\n");
    }

    /// <summary>Builds "Code: A C 4 K M P" from a prefix and a code.</summary>
    private static string SpellOut(string prefix, string code)
    {
        // Two characters per code character plus the prefix and its separator.
        StringBuilder builder = new(prefix.Length + 2 + (code.Length * 2));

        builder.Append(prefix).Append(": ");

        for (int i = 0; i < code.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(' ');
            }

            builder.Append(code[i]);
        }

        return builder.ToString();
    }

    /// <summary>Picks the fallback anchor's label.</summary>
    private string FallbackLabel(PageStrings strings) => _fallbackTarget switch
    {
        FallbackTarget.AppStore => strings.ContinueToAppStore,
        FallbackTarget.GooglePlay => strings.ContinueToGooglePlay,
        FallbackTarget.OtherStore => strings.ContinueToStore,
        _ => strings.ContinueToWebsite,
    };

    /// <summary>
    /// Turns a URL into the short, readable form shown on the page: host and path, without the scheme,
    /// the query or the fragment.
    /// </summary>
    /// <param name="url">The URL the anchor carries.</param>
    /// <returns>Text for display. Never used as a URL.</returns>
    /// <remarks>
    /// The query is dropped rather than truncated. It carries the click id and the campaign parameters,
    /// which are noise to the user and are exactly the part of the URL that a phishing target would want
    /// to fill with plausible-looking text.
    /// </remarks>
    private static string Shorten(string url)
    {
        string display = url;

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) &&
            (parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
             parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            string path = parsed.AbsolutePath;

            display = path.Length <= 1
                ? parsed.Authority
                : string.Concat(parsed.Authority, path);
        }

        return display.Length <= MaxDisplayLength
            ? display
            : string.Concat(display.AsSpan(0, MaxDisplayLength - 1), "…");
    }
}
