using Kyberware.Cli.Credentials;
using Kyberware.Cli.Output;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The values the workspace commands read from the command line, checked before any request: a
/// workspace reference, a new slug, a display name and a consent mode.
/// </summary>
/// <remarks>
/// Slugs are folded as the server folds them (<see cref="SlugPolicy.TryNormalize"/>: compatibility form,
/// trimmed, lower case, <c>[a-z0-9_-]</c>), so <c>ACME</c> and a fullwidth <c>ａｃｍｅ</c> name the workspace
/// <c>acme</c>. Workspace slugs have no reserved words and no "looks generated" rule, unlike link slugs.
/// A typed text that a message repeats is redacted (<see cref="ApiKeyShape.RedactKeys"/>) and revealed
/// (<see cref="TerminalText.Reveal"/>), so a key pasted by mistake is never printed.
/// </remarks>
internal static class WorkspaceInputs
{
    /// <summary>The longest display name the server stores, in UTF-16 code units.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The message for an empty workspace reference (M1).</summary>
    public const string NameTheWorkspace = "Name the workspace by its slug or id, for example acme.";

    /// <summary>The message for a name that is empty or too long (M5).</summary>
    public const string NameRule = "The workspace name must be 1 to 200 characters.";

    /// <summary>The message for a consent mode that is not one of the three (M6, the part 6 wording).</summary>
    public const string ConsentModeRule = "--consent-mode must be off, aggregate_only or full.";

    /// <summary>Reads a <c>&lt;workspace&gt;</c> reference: the text trimmed.</summary>
    /// <param name="text">The reference as typed.</param>
    /// <returns>The trimmed reference.</returns>
    /// <exception cref="CliException">The reference is empty or blank (M1, exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ParseReference(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.Trim();
        return trimmed.Length == 0 ? throw new CliException(NameTheWorkspace, ExitCodes.Usage) : trimmed;
    }

    /// <summary>
    /// Reads the slug of a new workspace: folded as the server folds it, and 3 to 64 characters of
    /// <c>[a-z0-9_-]</c>.
    /// </summary>
    /// <param name="text">The slug as typed.</param>
    /// <returns>The folded slug, as the server stores it.</returns>
    /// <exception cref="CliException">
    /// The text is not a workspace slug (M4: <c>"&lt;text&gt;" is not a workspace slug. …</c>, the text redacted),
    /// exit code <see cref="ExitCodes.Usage"/>.
    /// </exception>
    public static string ParseSlug(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (SlugPolicy.TryNormalize(text, out string slug) && slug.Length >= SlugPolicy.MinCustomLength)
        {
            return slug;
        }

        throw new CliException(
            "\"" + Echo(text.Trim())
                + "\" is not a workspace slug. Use 3 to 64 lower-case letters, digits, hyphens or underscores, for example acme.",
            ExitCodes.Usage);
    }

    /// <summary>
    /// Folds a typed slug the way the server folds slugs, for comparing it with the slugs of the
    /// workspace list: the result of <see cref="SlugPolicy.TryNormalize"/>, else the text trimmed and in
    /// lower case (a text no slug can equal, which then matches nothing).
    /// </summary>
    /// <param name="text">The text as typed.</param>
    /// <returns>The folded text.</returns>
    public static string FoldSlug(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SlugPolicy.TryNormalize(text, out string slug) ? slug : text.Trim().ToLowerInvariant();
    }

    /// <summary>Reads a display name: trimmed, 1 to <see cref="MaxNameLength"/> UTF-16 code units.</summary>
    /// <param name="text">The name as typed.</param>
    /// <returns>The trimmed name.</returns>
    /// <exception cref="CliException">The name is empty or too long (M5, exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ParseName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string name = text.Trim();
        return name.Length is 0 or > MaxNameLength ? throw new CliException(NameRule, ExitCodes.Usage) : name;
    }

    /// <summary>Reads a consent mode: trimmed, either case.</summary>
    /// <param name="text">The mode as typed.</param>
    /// <returns><c>off</c>, <c>aggregate_only</c> or <c>full</c>.</returns>
    /// <exception cref="CliException">The value is not one of the modes (M6, exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ParseConsentMode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string mode = text.Trim().ToLowerInvariant();
        return ConsentModes.Rank(mode) is null ? throw new CliException(ConsentModeRule, ExitCodes.Usage) : mode;
    }

    /// <summary>A typed text as a message repeats it: keys redacted, nothing invisible left.</summary>
    /// <param name="text">The text as typed.</param>
    /// <returns>The text to show.</returns>
    public static string Echo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TerminalText.Reveal(ApiKeyShape.RedactKeys(text));
    }
}
