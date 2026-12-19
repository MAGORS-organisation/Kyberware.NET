namespace Kyberware.Cli.Infrastructure.Editing;

/// <summary>How one run of an external editor ended.</summary>
/// <param name="ExitCode">The editor's exit code; anything but 0 means the edit was abandoned.</param>
/// <param name="Elapsed">
/// How long the editor ran. A run of less than a second without changes usually means the editor
/// handed the file to a window that was already open and returned at once (Windows Notepad does this).
/// </param>
internal sealed record EditorRun(int ExitCode, TimeSpan Elapsed);
