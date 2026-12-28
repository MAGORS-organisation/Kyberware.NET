namespace Kyberware.Domain.Routing;

/// <summary>
/// When the action <c>app_or_store</c> shows the interstitial. <c>auto</c>: in an in-app browser, on iOS, and on
/// Android. <c>always</c>: in each browser. <c>never</c>: only in an in-app browser, because a redirect cannot open an
/// app from there.
/// </summary>
/// <remarks>
/// The interstitial exists because an in-app webview only hands a Universal Link or an App Link
/// to the operating system on a genuine tap of an <c>&lt;a&gt;</c> element; a scripted navigation
/// is not a user gesture. <see cref="Never"/> therefore never suppresses the interstitial
/// for an in-app webview — it only suppresses it where a plain redirect actually works.
/// </remarks>
public enum InterstitialMode
{
    /// <summary>Decide from the client: interstitial for in-app webviews and mobile, redirect for desktop.</summary>
    Auto = 0,

    /// <summary>Always render the interstitial page, even for an ordinary mobile browser.</summary>
    Always = 1,

    /// <summary>Never render the interstitial for clients where a redirect works; in-app webviews still get it.</summary>
    Never = 2,
}
