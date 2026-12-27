using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Commands.Privacy;

/// <summary>
/// The <c>&lt;install-id&gt;</c> of <c>kyberware privacy erase</c>: checked as the server checks it before anything
/// is sent, and kept in its case, because the server matches it exactly.
/// </summary>
/// <remarks>
/// The id travels as a path segment. The server's router decodes every escape but <c>%2F</c>, so an id that holds
/// <c>/</c> would arrive changed, and the dot segments <c>.</c> and <c>..</c> disappear from the path before it is sent.
/// Such ids cannot be erased through this route, and since 1.0.0-b1 the server does not store them
/// (<see cref="InstallIdentifier"/>).
/// </remarks>
internal static partial class InstallIdInput
{
    /// <summary>The most characters an install id may have (UTF-16 code units, as the server counts).</summary>
    public const int MaxLength = InstallIdentifier.MaxLength;

    /// <summary>An install id as the Kyberware SDKs report one.</summary>
    public const string Example = "3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13";

    /// <summary>The hint of most refusals.</summary>
    internal const string CopyHint = "Copy the id exactly as the Kyberware SDK reported it.";

    /// <summary>The message for an empty id.</summary>
    internal const string Missing = "Name the install id, for example " + Example + ".";

    /// <summary>The message for an id shaped like a key.</summary>
    internal const string LooksLikeKey = "This looks like a Kyberware key, not an install id, so it was not sent.";

    /// <summary>The hint for an id shaped like a key.</summary>
    internal const string LooksLikeKeyHint =
        "Give the install id the Kyberware SDK reported. If this is a real key, it is now in your shell history: revoke it if it still works.";

    /// <summary>The message for an id with white space or control characters.</summary>
    internal const string UnsafeCharacters = "An install id has no spaces or control characters.";

    /// <summary>The hint for an id with white space or control characters: an older server can have stored such an id.</summary>
    internal const string UnsafeCharactersHint =
        CopyHint + " If it has such a character there too, ask the operator of your Kyberware server to erase it.";

    /// <summary>The message for an id the path cannot carry.</summary>
    internal const string NotAddressable =
        "The CLI cannot erase an install id that contains / or is . or ..: the API reads the id from the URL path, where these change its meaning.";

    /// <summary>The hint for an id the path cannot carry.</summary>
    internal const string NotAddressableHint = "Ask the operator of your Kyberware server to erase it.";

    /// <summary>The placeholder a copied command shows when the id could carry shell syntax.</summary>
    private const string Placeholder = "<install-id>";

    /// <summary>
    /// Reads the argument: not empty, not shaped like a key, at most <see cref="MaxLength"/> characters, without white
    /// space or control characters, also at its ends, and neither holding <c>/</c> nor being <c>.</c> or <c>..</c>; the
    /// checks run in this order.
    /// </summary>
    /// <param name="id">The argument as typed. Without its white space it would be another id, so nothing is removed.</param>
    /// <returns>The same id.</returns>
    /// <exception cref="CliException">The id fails a check (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string Parse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new CliException(Missing, ExitCodes.Usage, CopyHint);
        }

        if (ApiKeyShape.LooksLikeKey(id))
        {
            throw new CliException(LooksLikeKey, ExitCodes.Usage, LooksLikeKeyHint);
        }

        if (id.Length > MaxLength)
        {
            throw new CliException(
                "An install id has at most " + MaxLength.ToString(CultureInfo.InvariantCulture) + " characters; this one has "
                    + DisplayFormat.Count(id.Length) + ".",
                ExitCodes.Usage,
                CopyHint);
        }

        if (id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            throw new CliException(UnsafeCharacters, ExitCodes.Usage, UnsafeCharactersHint);
        }

        if (id.Contains('/', StringComparison.Ordinal) || id is "." or "..")
        {
            throw new CliException(NotAddressable, ExitCodes.Usage, NotAddressableHint);
        }

        return id;
    }

    /// <summary>An install id as messages and questions show it, with nothing invisible left.</summary>
    /// <param name="installId">The install id.</param>
    /// <returns>The id through <see cref="TerminalText.Reveal"/>.</returns>
    public static string Display(string installId)
    {
        ArgumentNullException.ThrowIfNull(installId);
        return TerminalText.Reveal(installId);
    }

    /// <summary>
    /// The id in a command a hint suggests: the id itself when it is plain (a letter or digit, then letters,
    /// digits, <c>.</c>, <c>_</c>, <c>:</c> or <c>-</c>), else <c>&lt;install-id&gt;</c>, so a copied command never
    /// carries shell syntax.
    /// </summary>
    /// <param name="installId">The install id.</param>
    /// <returns>The reference.</returns>
    public static string CommandReference(string installId)
    {
        ArgumentNullException.ThrowIfNull(installId);
        return PlainId().IsMatch(installId) ? installId : Placeholder;
    }

    /// <summary>The lower-case form of a GUID that has an upper-case letter, which the Kyberware SDKs would have reported.</summary>
    /// <param name="installId">The install id.</param>
    /// <returns>The id in lower case, or <see langword="null"/> when it is no GUID in the <c>D</c> format or has no upper-case letter.</returns>
    public static string? LowerCaseSuggestion(string installId)
    {
        ArgumentNullException.ThrowIfNull(installId);

        return Guid.TryParseExact(installId, "D", out _) && installId.Any(char.IsAsciiLetterUpper)
            ? installId.ToLowerInvariant()
            : null;
    }

    /// <summary>A plain install id: a letter or digit, then letters, digits, <c>.</c>, <c>_</c>, <c>:</c> or <c>-</c>.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainId();
}
