using System.ComponentModel.DataAnnotations;

namespace Kyberware.Edge.Rendering;

/// <summary>
/// Configuration of every page the edge renders: the interstitial, the crawler preview and the
/// three status pages. Bound from <c>Kyberware:Edge:Interstitial</c>.
/// </summary>
/// <remarks>
/// The section is named after the interstitial because that is the page the operator thinks about, but
/// the branding and the appeal contact belong to all of them: a 410 page that does not look like the
/// link the user just clicked is worse than useless. The language is not configured: a page for a
/// visitor follows the <c>Accept-Language</c> header of its request, and the crawler preview is English.
/// </remarks>
public sealed class InterstitialOptions
{
    /// <summary>Configuration section this type binds to.</summary>
    public const string SectionName = "Kyberware:Edge:Interstitial";

    /// <summary>Default of <see cref="AutoRedirectMilliseconds"/>.</summary>
    public const int DefaultAutoRedirectMilliseconds = 1200;

    /// <summary>
    /// Whether the resolve pipeline may answer with an interstitial at all. When false, a routing rule
    /// asking for one degrades to the ordinary 302.
    /// </summary>
    /// <remarks>
    /// The renderer honours this flag by refusing to build a page, so a misconfigured deployment fails
    /// closed rather than serving a page the operator has switched off.
    /// </remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Delay before the page navigates to the fallback on its own, in milliseconds. Zero disables the
    /// automatic navigation entirely. A page that shows a claim code never navigates on its own.
    /// </summary>
    /// <remarks>
    /// This is a progressive enhancement and never the only path: the page always carries a real anchor
    /// the user can tap, because inside the Facebook, Instagram and TikTok webviews a Universal Link
    /// only fires on a genuine tap - <c>window.location</c> from a script is not a user gesture on iOS.
    /// The countdown can also be stopped from the page, which is what keeps a timed
    /// navigation compatible with WCAG 2.2 success criterion 2.2.1.
    /// </remarks>
    [Range(0, 60_000)]
    public int AutoRedirectMilliseconds { get; set; } = DefaultAutoRedirectMilliseconds;

    /// <summary>Where branding comes from. Defaults to <see cref="BrandingSource.Tenant"/>.</summary>
    public BrandingSource Branding { get; set; } = BrandingSource.Tenant;

    /// <summary>
    /// Product name shown when the tenant supplies none, or when <see cref="Branding"/> is
    /// <see cref="BrandingSource.Instance"/>.
    /// </summary>
    [StringLength(64)]
    public string? ProductName { get; set; }

    /// <summary>Absolute <c>https</c> URL of the instance logo. Values on any other scheme are ignored.</summary>
    [StringLength(512)]
    public string? LogoUrl { get; set; }

    /// <summary>
    /// Where a tenant whose link was quarantined after an abuse report appeals the decision.
    /// Shown on the 410 page.
    /// </summary>
    [StringLength(512)]
    public string? AppealUrl { get; set; }

    /// <summary>Mailbox that accepts appeals, shown on the 410 page when <see cref="AppealUrl"/> is unset.</summary>
    [StringLength(254)]
    public string? AppealEmail { get; set; }

    /// <summary>Absolute <c>https</c> URL of the operator's support or contact page, shown in the footer.</summary>
    [StringLength(512)]
    public string? SupportUrl { get; set; }

    /// <summary>Absolute <c>https</c> URL of the privacy notice, shown in the footer.</summary>
    [StringLength(512)]
    public string? PrivacyUrl { get; set; }

    /// <summary>
    /// Whether the interstitial may show a claim code when the resolve pipeline issued one.
    /// The code is only rendered when one is actually present.
    /// </summary>
    /// <remarks>
    /// When false the resolve pipeline issues no code at all, because a stored code that nobody was shown
    /// can only be guessed. Issuing is also governed by <c>Kyberware:Edge:ClaimCode</c>.
    /// </remarks>
    public bool ShowClaimCode { get; set; } = true;
}
