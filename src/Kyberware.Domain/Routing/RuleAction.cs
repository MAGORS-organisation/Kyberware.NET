using System.ComponentModel;

namespace Kyberware.Domain.Routing;

/// <summary>What happens when a routing rule matches.</summary>
/// <remarks>
/// The action describes intent, not the HTTP response. Turning intent into a concrete
/// <see cref="DecisionKind"/> is the job of <see cref="IRoutingEngine"/>, because the same
/// <see cref="RoutingActionKind.AppOrStore"/> action produces an interstitial in an in-app webview
/// and a plain redirect on the desktop.
/// </remarks>
public sealed record RuleAction
{
    /// <summary>What the rule does. It decides which of the URLs are necessary.</summary>
    public required RoutingActionKind Action { get; init; }

    /// <summary>
    /// The absolute web URL, with <c>http://</c> or <c>https://</c> and at most 2,048 characters. The action <c>web</c>
    /// needs it. Without it, each other action uses the target URL of the short link.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>
    /// The deep link path for the application, for example <c>/product/123</c>. It is a path and not a full URL, and it
    /// has at most 2,048 characters.
    /// </summary>
    public string? DeeplinkPath { get; init; }

    /// <summary>
    /// The absolute URL in the store, with <c>http://</c> or <c>https://</c> and at most 2,048 characters. The action
    /// <c>app_or_store</c> needs it, and so does <c>store_only</c>. Its own parameters stay.
    /// </summary>
    public string? StoreUrl { get; init; }

    /// <summary>
    /// Only for Android: the template of the text for the Play Install Referrer, with at most 2,048 characters. It has the form
    /// of a URL query, with an ampersand between two pairs, for example <c>dl_cid={click_id}</c> and
    /// <c>utm_source={utm_source}</c>. The placeholders are <c>{click_id}</c>, <c>{utm_source}</c>, <c>{utm_medium}</c>, <c>{utm_campaign}</c>,
    /// <c>{utm_term}</c>, <c>{utm_content}</c> and <c>{link_id}</c>. When the encoded text has more than 500 characters, the
    /// edge node leaves out the last pairs, but never the one with the click identifier. It always leaves out a
    /// <c>dl_cid</c> pair that alone has more than 500 characters.
    /// </summary>
    public string? ReferrerTemplate { get; init; }

    /// <summary>When the action <c>app_or_store</c> shows the interstitial.</summary>
    [DefaultValue(InterstitialMode.Auto)]
    public InterstitialMode Interstitial { get; init; } = InterstitialMode.Auto;
}
