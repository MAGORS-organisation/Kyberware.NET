using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// The platform and channel names the server knows, with the words the CLI shows for them. Used by
/// the rule lint, by <c>links rules add</c> and by <c>links test</c>.
/// </summary>
/// <remarks>
/// The channel names come from <see cref="ChannelNames"/>, the server's own constants, so a channel
/// added there needs only its display text here. The platform names are the server's
/// lowercase platform names (<c>RoutingEngine.PlatformName</c>).
/// </remarks>
internal static class ClientVocabulary
{
    /// <summary>The platforms, in the order the CLI lists them.</summary>
    public static IReadOnlyList<(string Name, string Display)> Platforms { get; } =
    [
        ("ios", "iPhone/iOS"),
        ("android", "Android"),
        ("desktop", "desktop"),
        ("other", "other"),
        ("unknown", "unknown"),
    ];

    /// <summary>The channels, in the order the CLI lists them.</summary>
    public static IReadOnlyList<(string Name, string Display)> Channels { get; } =
    [
        (ChannelNames.Unknown, "unknown channel"),
        (ChannelNames.Browser, "browser"),
        (ChannelNames.Crawler, "crawler"),
        (ChannelNames.InAppFacebook, "Facebook in-app"),
        (ChannelNames.InAppInstagram, "Instagram in-app"),
        (ChannelNames.InAppTikTok, "TikTok in-app"),
        (ChannelNames.InAppLinkedIn, "LinkedIn in-app"),
        (ChannelNames.InAppSnapchat, "Snapchat in-app"),
        (ChannelNames.InAppTwitter, "X in-app"),
        (ChannelNames.InAppWhatsApp, "WhatsApp in-app"),
        (ChannelNames.InAppTelegram, "Telegram in-app"),
        (ChannelNames.InAppPinterest, "Pinterest in-app"),
        (ChannelNames.InAppGeneric, "other in-app browser"),
        (ChannelNames.NativeApp, "app (SDK)"),
    ];

    /// <summary>The platform names as an English list: <c>ios, android, desktop, other or unknown</c>.</summary>
    public static string PlatformList { get; } = "ios, android, desktop, other or unknown";

    /// <summary>The channel names separated by commas, for messages such as <c>Use one of: …</c>.</summary>
    public static string ChannelList { get; } = string.Join(", ", Channels.Select(channel => channel.Name));

    /// <summary>Whether a value names a platform, ignoring case and surrounding white space.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> for <c>ios</c>, <c>android</c>, <c>desktop</c>, <c>other</c> and <c>unknown</c>.</returns>
    public static bool IsPlatform(string value) => Find(Platforms, value) is not null;

    /// <summary>Whether a value names a channel, ignoring case and surrounding white space.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> for a name of <see cref="ChannelNames"/>.</returns>
    public static bool IsChannel(string value) => Find(Channels, value) is not null;

    /// <summary>The canonical platform name for a value, ignoring case and surrounding white space.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The lowercase name, or <see langword="null"/> when the value is not a platform.</returns>
    public static string? PlatformName(string value) => Find(Platforms, value)?.Name;

    /// <summary>The canonical channel name for a value, ignoring case and surrounding white space.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The name, or <see langword="null"/> when the value is not a channel.</returns>
    public static string? ChannelName(string value) => Find(Channels, value)?.Name;

    /// <summary>The words shown for a platform, for example <c>iPhone/iOS</c> for <c>ios</c>.</summary>
    /// <param name="value">The platform name, in any case.</param>
    /// <returns>The display text, or <see langword="null"/> when the value is not a platform.</returns>
    public static string? PlatformDisplay(string value) => Find(Platforms, value)?.Display;

    /// <summary>The words shown for a channel, for example <c>Instagram in-app</c> for <c>in_app_ig</c>.</summary>
    /// <param name="value">The channel name, in any case.</param>
    /// <returns>The display text, or <see langword="null"/> when the value is not a channel.</returns>
    public static string? ChannelDisplay(string value) => Find(Channels, value)?.Display;

    /// <summary>Looks a value up in a vocabulary.</summary>
    /// <param name="vocabulary">The names and display texts.</param>
    /// <param name="value">The value, compared trimmed and ignoring case.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    private static (string Name, string Display)? Find(IReadOnlyList<(string Name, string Display)> vocabulary, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();
        foreach ((string Name, string Display) entry in vocabulary)
        {
            if (string.Equals(entry.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }
}
