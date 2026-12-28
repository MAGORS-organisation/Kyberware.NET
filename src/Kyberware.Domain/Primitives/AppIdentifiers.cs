using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Kyberware.Domain.Primitives;

/// <summary>
/// The forms of the identifiers that an application has at Apple and at Google. The API and the CLI client have the same rules.
/// </summary>
/// <remarks>
/// The edge node publishes these identifiers in the association files. iOS refuses the whole file of a host because of one
/// malformed entry, and then no application of this host opens a link.
/// </remarks>
public static partial class AppIdentifiers
{
    /// <summary>The most characters of a bundle identifier, of a package name, of a store identifier and of a custom URI scheme.</summary>
    public const int MaxLength = 255;

    /// <summary>The most fingerprints in each of the two lists of an application.</summary>
    public const int MaxFingerprints = 100;

    /// <summary>The number of characters of an Apple team identifier.</summary>
    public const int TeamIdLength = 10;

    /// <summary>The message for a text that is no iOS bundle identifier.</summary>
    public const string IosBundleIdRule =
        "An iOS bundle identifier has letters, digits and hyphens in at least two parts, with a dot between them, for example com.example.shop.";

    /// <summary>The message for a text that is no Android package name.</summary>
    public const string AndroidPackageNameRule =
        "An Android package name has at least two parts, with a dot between them. Each part starts with a letter and has letters, "
        + "digits and underscores, for example com.example.shop.";

    /// <summary>The message for a text that is no Apple team identifier.</summary>
    public const string TeamIdRule = "An Apple team identifier has 10 letters and digits, for example ABCDE12345.";

    /// <summary>Whether a text is an iOS bundle identifier, as it stands.</summary>
    /// <param name="value">The text.</param>
    /// <returns><see langword="true"/> for ASCII letters, digits and hyphens in at least two parts with a dot between them.</returns>
    public static bool IsIosBundleId([NotNullWhen(true)] string? value) =>
        value is { Length: <= MaxLength } && IosBundleId().IsMatch(value);

    /// <summary>Whether a text is an Android package name, as it stands.</summary>
    /// <param name="value">The text.</param>
    /// <returns>
    /// <see langword="true"/> for at least two parts with a dot between them, when each part starts with an ASCII letter and has only
    /// ASCII letters, digits and underscores.
    /// </returns>
    public static bool IsAndroidPackageName([NotNullWhen(true)] string? value) =>
        value is { Length: <= MaxLength } && AndroidPackageName().IsMatch(value);

    /// <summary>Whether a text is an Apple team identifier, in small letters or in capitals. Apple writes it in capitals.</summary>
    /// <param name="value">The text.</param>
    /// <returns><see langword="true"/> for 10 ASCII letters and digits.</returns>
    public static bool IsTeamId([NotNullWhen(true)] string? value) => value is { Length: TeamIdLength } && value.All(char.IsAsciiLetterOrDigit);

    [GeneratedRegex(@"^[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex IosBundleId();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex AndroidPackageName();
}
