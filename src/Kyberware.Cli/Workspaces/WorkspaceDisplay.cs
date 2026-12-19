using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// How the workspace commands show the text of a workspace that the server sent: every value through
/// <see cref="TerminalText.Reveal"/>, so a control or format character (such as a bidirectional override)
/// shows as U+FFFD instead of acting on the terminal or reordering the line.
/// </summary>
/// <remarks>
/// Messages, questions and hints name a workspace by its slug, which the server keeps to
/// <c>[a-z0-9_-]</c>, so it is always typeable and shell-safe; the display name, which is free text,
/// appears only in tables and detail blocks.
/// </remarks>
internal static class WorkspaceDisplay
{
    /// <summary>The slug of a workspace as messages show it.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <returns>The slug, with nothing invisible left.</returns>
    public static string Slug(TenantResponse workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return TerminalText.Reveal(workspace.Slug ?? string.Empty);
    }

    /// <summary>A text value of a workspace as tables show it: as sent, with nothing invisible left.</summary>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <returns>The value to show; an empty text for <see langword="null"/>.</returns>
    public static string Text(string? value) => TerminalText.Reveal(value ?? string.Empty);
}
