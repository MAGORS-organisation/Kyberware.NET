using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The client presets of <c>kyberware links test --preset</c>: phones in their browser and in the
/// in-app browsers of Instagram, Facebook and TikTok, and a desktop browser.
/// </summary>
/// <remarks>
/// Presets carry no country, language or region: a rule that needs one of them never matches a
/// client without it, which <c>links test</c> points out with the option to add.
/// </remarks>
internal static class SimulationPresets
{
    /// <summary>The iOS version the iPhone presets describe.</summary>
    private const string IosVersion = "18.0";

    /// <summary>The Android version the Android presets describe.</summary>
    private const string AndroidVersion = "15";

    /// <summary>The platform name of iOS.</summary>
    private const string Ios = "ios";

    /// <summary>The platform name of Android.</summary>
    private const string Android = "android";

    /// <summary>Every preset, in the order they are listed.</summary>
    public static IReadOnlyList<SimulationPreset> All { get; } =
    [
        new(
            "iphone-safari",
            Ios,
            ChannelNames.Browser,
            IosVersion,
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1"),
        new(
            "iphone-instagram",
            Ios,
            ChannelNames.InAppInstagram,
            IosVersion,
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148 Instagram 350.0.0.18.110 (iPhone15,2; iOS 18_0; en_US; en; scale=3.00; 1179x2556; 0)"),
        new(
            "iphone-facebook",
            Ios,
            ChannelNames.InAppFacebook,
            IosVersion,
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148 [FBAN/FBIOS;FBAV/480.0.0.40.104;FBBV/0;FBDV/iPhone15,2;FBMD/iPhone;FBSN/iOS;FBSV/18.0;FBSS/3;FBID/phone;FBLC/en_US;FBOP/5]"),
        new(
            "iphone-tiktok",
            Ios,
            ChannelNames.InAppTikTok,
            IosVersion,
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148 musical_ly_37.0.0 JsSdk/2.0 NetType/WIFI Channel/App Store ByteLocale/en Region/US"),
        new(
            "android-chrome",
            Android,
            ChannelNames.Browser,
            AndroidVersion,
            "Mozilla/5.0 (Linux; Android 15; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36"),
        new(
            "android-instagram",
            Android,
            ChannelNames.InAppInstagram,
            AndroidVersion,
            "Mozilla/5.0 (Linux; Android 15; Pixel 8 Build/AP4A.250105.002; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0.0.0 Mobile Safari/537.36 Instagram 350.0.0.18.110 Android (35/15; 420dpi; 1080x2400; Google/google; Pixel 8; shiba; shiba; en_US; 0)"),
        new(
            "android-facebook",
            Android,
            ChannelNames.InAppFacebook,
            AndroidVersion,
            "Mozilla/5.0 (Linux; Android 15; Pixel 8 Build/AP4A.250105.002; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0.0.0 Mobile Safari/537.36 [FB_IAB/FB4A;FBAV/480.0.0.40.104;]"),
        new(
            "android-tiktok",
            Android,
            ChannelNames.InAppTikTok,
            AndroidVersion,
            "Mozilla/5.0 (Linux; Android 15; Pixel 8 Build/AP4A.250105.002; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0.0.0 Mobile Safari/537.36 musical_ly_2023700040 JsSdk/1.0 NetType/WIFI Channel/googleplay AppName/musical_ly app_version/37.0.4 ByteLocale/en Region/US"),
        new(
            "desktop",
            "desktop",
            ChannelNames.Browser,
            null,
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"),
    ];

    /// <summary>The preset names separated by commas, for messages and hints.</summary>
    public static string Names { get; } = string.Join(", ", All.Select(preset => preset.Name));

    /// <summary>Finds a preset by its name, ignoring case and surrounding white space.</summary>
    /// <param name="name">The name as typed.</param>
    /// <returns>The preset, or <see langword="null"/> when there is none of that name.</returns>
    public static SimulationPreset? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string trimmed = name.Trim();
        return All.FirstOrDefault(preset => string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }
}
