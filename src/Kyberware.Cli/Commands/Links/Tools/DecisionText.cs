using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// Says in words what the edge does with the decision of a simulation, as <c>kyberware links test</c>
/// shows it, and whether the client ends up at the web URL.
/// </summary>
/// <remarks>
/// The response has <see cref="SimulateResponse.Url"/> for every decision whose rule or link has a web
/// URL, so the URL alone does not prove the client goes there. A store decision on a platform
/// without a store is reported as <c>web</c> with a store URL: the edge redirects to the store page.
/// </remarks>
internal static class DecisionText
{
    /// <summary>The words for a decision.</summary>
    /// <param name="result">The simulation result.</param>
    /// <param name="action">The action of the matched rule in the link's rules, or <see langword="null"/> when unknown.</param>
    /// <returns>For example <c>redirect (302) to the App Store</c>; the decision name for a decision this CLI does not know.</returns>
    public static string Describe(SimulateResponse result, RuleAction? action)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Decision switch
        {
            DecisionNames.Web => string.IsNullOrWhiteSpace(result.StoreUrl)
                ? "redirect (302) to the web URL"
                : "redirect (302) to the store page " + result.StoreUrl,
            DecisionNames.StoreIos => "redirect (302) to the App Store",
            DecisionNames.StoreAndroid => "redirect (302) to Google Play",
            DecisionNames.AppOpen => "open the app: a 302 to the deep link when it is a web link, otherwise the interstitial page",
            DecisionNames.Interstitial => IsAppOnly(action)
                ? "interstitial page (200): open the app, otherwise the web URL"
                : "interstitial page (200): open the app, otherwise the store",
            DecisionNames.Blocked => "blocked: the edge answers 410 Gone",
            DecisionNames.NotFound => string.IsNullOrWhiteSpace(result.MatchedRuleId)
                ? "not found (404)"
                : "not found (404): the rule that matched has no URL to send the client to",
            _ => result.Decision,
        };
    }

    /// <summary>
    /// Whether the client is sent to the web URL: a web decision without a store URL, or an app
    /// decision of an app-only rule, whose fallback is the web URL.
    /// </summary>
    /// <param name="result">The simulation result.</param>
    /// <param name="action">The action of the matched rule, or <see langword="null"/> when unknown.</param>
    /// <returns><see langword="true"/> when the web URL is where the client may end up.</returns>
    public static bool ShowsWebUrl(SimulateResponse result, RuleAction? action)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Decision switch
        {
            DecisionNames.Web => string.IsNullOrWhiteSpace(result.StoreUrl),
            DecisionNames.AppOpen or DecisionNames.Interstitial => IsAppOnly(action),
            _ => false,
        };
    }

    /// <summary>Whether an action sends a client to the app only, with the web URL as the fallback.</summary>
    /// <param name="action">The action, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> for <see cref="RoutingActionKind.AppOnly"/>.</returns>
    private static bool IsAppOnly(RuleAction? action) => action?.Action == RoutingActionKind.AppOnly;
}
