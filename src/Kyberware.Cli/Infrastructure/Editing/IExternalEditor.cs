namespace Kyberware.Cli.Infrastructure.Editing;

/// <summary>
/// The user's text editor, started on a file for <c>kyberware links rules edit</c>. The program is
/// <see cref="ProcessEditor"/>; tests supply one of their own.
/// </summary>
internal interface IExternalEditor
{
    /// <summary>The editor command as configured, for example <c>code --wait</c>, for messages.</summary>
    string DisplayName { get; }

    /// <summary>Opens a file in the editor and waits until the editor exits.</summary>
    /// <param name="filePath">The full path of the file to edit.</param>
    /// <param name="cancellationToken">
    /// Checked before the editor starts only. The wait for the editor is never cancelled: Ctrl+C while
    /// the editor runs belongs to the editor.
    /// </param>
    /// <returns>The editor's exit code and how long it ran.</returns>
    /// <exception cref="CliException">The editor could not be started (exit code <see cref="ExitCodes.Usage"/>).</exception>
    Task<EditorRun> EditAsync(string filePath, CancellationToken cancellationToken);
}
