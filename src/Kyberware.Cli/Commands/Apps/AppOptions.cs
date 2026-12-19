using System.CommandLine;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// The options of <c>apps add</c> and <c>apps edit</c>, each built new per command.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>
/// Text options are <see cref="Option{T}"/> of nullable strings without a default, so <c>""</c> (which
/// <c>apps edit</c> sends to clear a member) stays distinct from an option that was not given.
/// </item>
/// <item>
/// Repeatable options take one value per token; a value may hold a comma list, which
/// <c>LinkOptionParsers.SplitList</c> splits. When such an option is not given its value is an empty
/// array or <see langword="null"/>; both mean the same.
/// </item>
/// </list>
/// </remarks>
internal static class AppOptions
{
    /// <summary>The help text of <c>--fingerprint</c>.</summary>
    public const string FingerprintDescription =
        "SHA-256 of the app signing key certificate, from Play Console under Test and release, App integrity; not your upload key.";

    /// <summary>The help text of <c>--play-signing-fingerprints</c>.</summary>
    public const string PlaySigningDescription =
        "The fingerprints Play App Signing shows for this app. The server warns when a registered fingerprint is not among them.";

    /// <summary><c>--team-id &lt;id&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> TeamId(string description) => Text("--team-id", "id", description);

    /// <summary><c>--store-id &lt;id&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> StoreId(string description) => Text("--store-id", "id", description);

    /// <summary><c>--store-url &lt;url&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> StoreUrl(string description) => Text("--store-url", "url", description);

    /// <summary><c>--custom-scheme &lt;scheme&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> CustomScheme(string description) => Text("--custom-scheme", "scheme", description);

    /// <summary><c>--min-version &lt;version&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> MinVersion(string description) => Text("--min-version", "version", description);

    /// <summary><c>--app-clip &lt;bundle-id&gt;</c>.</summary>
    /// <param name="description">The help text of the command.</param>
    /// <returns>The option.</returns>
    public static Option<string?> AppClip(string description) => Text("--app-clip", "bundle-id", description);

    /// <summary><c>--fingerprint &lt;sha256&gt;</c>, repeatable (<c>apps add</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> Fingerprint() => Repeatable("--fingerprint", "sha256", FingerprintDescription);

    /// <summary><c>--fingerprints &lt;list&gt;</c>: replaces every fingerprint (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Fingerprints() =>
        Text(
            "--fingerprints",
            "list",
            "Replace the SHA-256 fingerprints of the app signing key with this comma-separated list; \"\" removes them all."
                + " Android only. Excludes --add-fingerprint and --remove-fingerprint.");

    /// <summary><c>--add-fingerprint &lt;sha256&gt;</c>, repeatable (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> AddFingerprint() =>
        Repeatable(
            "--add-fingerprint",
            "sha256",
            "Add a SHA-256 fingerprint of the app signing key. Repeat the option or separate fingerprints with commas. Android only.");

    /// <summary><c>--remove-fingerprint &lt;sha256&gt;</c>, repeatable (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> RemoveFingerprint() =>
        Repeatable(
            "--remove-fingerprint",
            "sha256",
            "Remove a SHA-256 fingerprint. Repeat the option or separate fingerprints with commas. Android only.");

    /// <summary><c>--play-signing-fingerprints &lt;list&gt;</c> (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string?> PlaySigningFingerprints() =>
        Text("--play-signing-fingerprints", "list", PlaySigningDescription);

    /// <summary><c>--domain &lt;host|id&gt;</c>, repeatable (<c>apps add</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> Domain() =>
        Repeatable(
            "--domain",
            "host|id",
            "Pair the app with this domain, by host or id. Repeat the option or separate domains with commas."
                + " Without it the app is paired with the default domain. Excludes --no-domain.");

    /// <summary><c>--no-domain</c> (<c>apps add</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<bool> NoDomain() =>
        new("--no-domain")
        {
            Description = "Pair the app with no domain. Excludes --domain.",
        };

    /// <summary><c>--domains &lt;list&gt;</c>: replaces every pairing (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Domains() =>
        Text(
            "--domains",
            "list",
            "Pair the app with exactly these domains, by host or id, separated by commas; \"\" unpairs it from every domain."
                + " Excludes --add-domain and --remove-domain.");

    /// <summary><c>--add-domain &lt;host|id&gt;</c>, repeatable (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> AddDomain() =>
        Repeatable(
            "--add-domain",
            "host|id",
            "Pair the app with this domain too, by host or id. Repeat the option or separate domains with commas.");

    /// <summary><c>--remove-domain &lt;host|id&gt;</c>, repeatable (<c>apps edit</c>).</summary>
    /// <returns>The option.</returns>
    public static Option<string[]> RemoveDomain() =>
        Repeatable(
            "--remove-domain",
            "host|id",
            "Unpair the app from this domain, by host or id. Repeat the option or separate domains with commas.");

    /// <summary>Whether a repeatable option was given: its value holds at least one token.</summary>
    /// <param name="values">The value of the option.</param>
    /// <returns><see langword="true"/> when it was given.</returns>
    public static bool Given(string[]? values) => values is { Length: > 0 };

    /// <summary>A text option without a default.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Text(string name, string helpName, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        return new Option<string?>(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.ExactlyOne,
        };
    }

    /// <summary>A repeatable option: one value per token, at least one value when given.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string[]> Repeatable(string name, string helpName, string description) =>
        new(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
}
