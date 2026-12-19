using System.Text;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Builds the <c>links test</c> command that shows a changed rule at work (§3.4), printed after
/// <c>links rules edit</c> and <c>links rules add</c>.
/// </summary>
internal static class RuleTestHint
{
    /// <summary>The preset for a desktop browser, also used when the rule names no platform.</summary>
    private const string DesktopPreset = "desktop";

    /// <summary>
    /// The command: <c>kyberware links test &lt;ref&gt; --preset &lt;p&gt;</c>, plus
    /// <c>--country</c>, <c>--language</c> and <c>--region</c> with the rule's first value of each.
    /// </summary>
    /// <param name="rule">
    /// The rule to show; <see langword="null"/> or the default rule gives <c>--preset desktop</c>.
    /// </param>
    /// <param name="reference">How the user names the link in a command, for example <c>autumn</c>.</param>
    /// <returns>The command line.</returns>
    /// <remarks>
    /// The preset follows the rule's first platform: <c>ios</c> gives <c>iphone-safari</c>,
    /// <c>android</c> gives <c>android-chrome</c>, anything else <c>desktop</c>. A first channel of
    /// <c>in_app_ig</c>, <c>in_app_fb</c> or <c>in_app_tiktok</c> picks that app's preset instead:
    /// <c>iphone-…</c> for iOS or no platform, <c>android-…</c> for Android.
    /// </remarks>
    public static string For(RoutingRule? rule, string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        RuleCondition? when = rule?.When;
        StringBuilder builder = new("kyberware links test ");
        builder.Append(reference).Append(" --preset ").Append(Preset(when));
        if (First(when?.Country) is { } country)
        {
            builder.Append(" --country ").Append(country);
        }

        if (First(when?.Language) is { } language)
        {
            builder.Append(" --language ").Append(language);
        }

        if (First(when?.Region) is { } region)
        {
            builder.Append(" --region ").Append(region.Contains(' ', StringComparison.Ordinal) ? "\"" + region + "\"" : region);
        }

        return builder.ToString();
    }

    /// <summary>The preset that matches a condition.</summary>
    /// <param name="when">The condition, or <see langword="null"/>.</param>
    /// <returns>The preset name.</returns>
    private static string Preset(RuleCondition? when)
    {
        string? platform = First(when?.Platform)?.ToLowerInvariant();
        string? app = First(when?.Channel)?.ToLowerInvariant() switch
        {
            ChannelNames.InAppInstagram => "instagram",
            ChannelNames.InAppFacebook => "facebook",
            ChannelNames.InAppTikTok => "tiktok",
            _ => null,
        };

        return platform switch
        {
            "ios" => app is null ? "iphone-safari" : "iphone-" + app,
            "android" => app is null ? "android-chrome" : "android-" + app,
            null => app is null ? DesktopPreset : "iphone-" + app,
            _ => DesktopPreset,
        };
    }

    /// <summary>The first non-blank value of a list, trimmed.</summary>
    /// <param name="values">The list, or <see langword="null"/>.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    private static string? First(string[]? values)
    {
        if (values is null)
        {
            return null;
        }

        foreach (string value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
