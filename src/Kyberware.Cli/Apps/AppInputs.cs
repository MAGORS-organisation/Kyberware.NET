using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Links;

namespace Kyberware.Cli.Apps;

/// <summary>
/// Reads what the user types for an app: the platform, the bundle id or package name, the Apple team
/// id, the App Store id and SHA-256 signing certificate fingerprints. The server checks none of the
/// first three (any non-blank bundle id is stored), and a typo silently breaks Universal Links and
/// App Links, so the CLI checks them before any request.
/// </summary>
/// <remarks>
/// Every message that repeats the typed value passes it through <see cref="ApiKeyShape.RedactKeys"/>,
/// so a key pasted by mistake is never printed.
/// </remarks>
internal static partial class AppInputs
{
    /// <summary>The platform name of iOS apps, as the API writes it.</summary>
    public const string Ios = "ios";

    /// <summary>The platform name of Android apps, as the API writes it.</summary>
    public const string Android = "android";

    /// <summary>The longest bundle id or package name accepted.</summary>
    public const int MaxBundleIdLength = 255;

    /// <summary>The number of hexadecimal digits of a SHA-256 fingerprint.</summary>
    private const int FingerprintDigits = 64;

    /// <summary>The length of a fingerprint in the stored form <c>AA:BB:…</c>.</summary>
    private const int FingerprintLength = FingerprintDigits + (FingerprintDigits / 2) - 1;

    /// <summary>The number of characters of an Apple team id.</summary>
    private const int TeamIdLength = 10;

    /// <summary>The optional prefix of an App Store id, as in <c>id123456789</c>.</summary>
    private const string AppStoreIdPrefix = "id";

    /// <summary>Reads the platform argument: <c>ios</c> or <c>android</c>, ignoring case and surrounding spaces.</summary>
    /// <param name="text">The typed platform.</param>
    /// <returns><see cref="Ios"/> or <see cref="Android"/>.</returns>
    /// <exception cref="CliException">Any other value (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ParsePlatform(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string platform = NormalizePlatform(text);
        if (platform is Ios or Android)
        {
            return platform;
        }

        throw new CliException("The platform must be ios or android.", ExitCodes.Usage);
    }

    /// <summary>
    /// Whether a text is a bundle id of a platform, as it stands (no trimming): for iOS letters, digits
    /// and hyphens in at least two parts joined by dots; for Android at least two parts that start with
    /// a letter and hold letters, digits and underscores; at most <see cref="MaxBundleIdLength"/>
    /// characters, ASCII only.
    /// </summary>
    /// <param name="text">The bundle id.</param>
    /// <param name="platform">The platform, <c>ios</c> or <c>android</c> in any case; any other platform matches nothing.</param>
    /// <returns><see langword="true"/> when the text follows the grammar of the platform.</returns>
    public static bool IsBundleId(string text, string platform)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(platform);

        if (text.Length is 0 or > MaxBundleIdLength)
        {
            return false;
        }

        return NormalizePlatform(platform) switch
        {
            Ios => IosBundleId().IsMatch(text),
            Android => AndroidPackageName().IsMatch(text),
            _ => false,
        };
    }

    /// <summary>Reads a bundle id or package name for a platform.</summary>
    /// <param name="text">The typed bundle id; surrounding spaces are removed.</param>
    /// <param name="platform">The platform, <c>ios</c> or <c>android</c> in any case.</param>
    /// <returns>The trimmed bundle id.</returns>
    /// <exception cref="CliException">
    /// The text does not follow the grammar of <see cref="IsBundleId"/> (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    /// <exception cref="ArgumentException">The platform is neither iOS nor Android.</exception>
    public static string ParseBundleId(string text, string platform)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(platform);

        string normalized = NormalizePlatform(platform);
        string bundleId = text.Trim();
        if (normalized == Ios)
        {
            return IsBundleId(bundleId, Ios)
                ? bundleId
                : throw new CliException(
                    Quote(bundleId) + " is not an iOS bundle id. It looks like com.example.shop: letters, digits and hyphens in parts"
                        + " joined by dots.",
                    ExitCodes.Usage);
        }

        if (normalized == Android)
        {
            return IsBundleId(bundleId, Android)
                ? bundleId
                : throw new CliException(
                    Quote(bundleId) + " is not an Android package name. It looks like com.example.shop: parts that start with a letter,"
                        + " joined by dots.",
                    ExitCodes.Usage);
        }

        throw new ArgumentException("The platform must be ios or android.", nameof(platform));
    }

    /// <summary>Reads an Apple team id: 10 ASCII letters and digits.</summary>
    /// <param name="text">The typed team id; surrounding spaces are removed.</param>
    /// <returns>The team id in upper case, for example <c>ABCDE12345</c>.</returns>
    /// <exception cref="CliException">The text is not a team id (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ParseTeamId(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string teamId = text.Trim();
        if (teamId.Length == TeamIdLength && teamId.All(char.IsAsciiLetterOrDigit))
        {
            return teamId.ToUpperInvariant();
        }

        throw new CliException(
            Quote(teamId) + " is not an Apple team id. It has 10 letters and digits, for example ABCDE12345; developer.apple.com"
                + " shows it under Membership.",
            ExitCodes.Usage);
    }

    /// <summary>
    /// The digits of a numeric App Store id: the text trimmed, without an optional <c>id</c> prefix
    /// (any case), when what is left is ASCII digits.
    /// </summary>
    /// <param name="text">The store id, for example <c>123456789</c> or <c>id123456789</c>, or <see langword="null"/>.</param>
    /// <returns>The digits, for example <c>123456789</c>; <see langword="null"/> for anything else.</returns>
    public static string? NumericAppStoreId(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string value = text.Trim();
        if (value.StartsWith(AppStoreIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[AppStoreIdPrefix.Length..];
        }

        return value.Length > 0 && value.All(char.IsAsciiDigit) ? value : null;
    }

    /// <summary>
    /// Normalizes a SHA-256 signing certificate fingerprint as the server does: colons and spaces are
    /// removed, then surrounding white space, and the 64 hexadecimal digits are written in upper case
    /// in pairs joined by colons.
    /// </summary>
    /// <param name="text">The fingerprint, with or without colons, in any case.</param>
    /// <returns>The stored form, for example <c>14:6D:E9:…</c> (95 characters).</returns>
    /// <exception cref="CliException">The text is not 64 hexadecimal digits (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string NormalizeFingerprint(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string hex = text
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
        if (hex.Length != FingerprintDigits || !hex.All(char.IsAsciiHexDigit))
        {
            throw new CliException(
                Quote(text.Trim()) + " is not a SHA-256 fingerprint. It has 64 hexadecimal digits, with or without colons.",
                ExitCodes.Usage);
        }

        StringBuilder builder = new(FingerprintLength);
        for (int i = 0; i < FingerprintDigits; i += 2)
        {
            if (i > 0)
            {
                builder.Append(':');
            }

            builder.Append(hex, i, 2);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Reads a repeatable fingerprint option: every value may hold a comma list
    /// (<see cref="LinkOptionParsers.SplitList"/>), every entry is normalized with
    /// <see cref="NormalizeFingerprint"/>, and a fingerprint given twice counts once.
    /// </summary>
    /// <param name="values">The values of the option, or <see langword="null"/> when it was not given.</param>
    /// <returns>The normalized fingerprints in the order first given; empty when there are none.</returns>
    /// <exception cref="CliException">An entry is not a fingerprint (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static IReadOnlyList<string> NormalizeFingerprints(IEnumerable<string>? values) =>
        [.. LinkOptionParsers.SplitList(values).Select(NormalizeFingerprint).Distinct(StringComparer.Ordinal)];

    /// <summary>A platform name trimmed and in lower case.</summary>
    /// <param name="platform">The platform.</param>
    /// <returns>The normalized name.</returns>
    private static string NormalizePlatform(string platform) => platform.Trim().ToLowerInvariant();

    /// <summary>A typed value in quotes for a message, with anything that looks like a key redacted.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The quoted value.</returns>
    private static string Quote(string value) => "\"" + ApiKeyShape.RedactKeys(value) + "\"";

    /// <summary>The grammar of an iOS bundle id: letters, digits and hyphens in at least two parts joined by dots.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex IosBundleId();

    /// <summary>
    /// The grammar of an Android package name: at least two parts joined by dots, each starting with a
    /// letter and holding letters, digits and underscores.
    /// </summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex AndroidPackageName();
}
