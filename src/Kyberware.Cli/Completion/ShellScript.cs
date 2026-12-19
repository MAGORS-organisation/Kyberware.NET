namespace Kyberware.Cli.Completion;

/// <summary>The completion script of one shell, with the texts of its <c>kyberware completion</c> subcommand.</summary>
/// <param name="Shell">The shell.</param>
/// <param name="Name">The subcommand name, for example <c>powershell</c>.</param>
/// <param name="DisplayName">The shell's name in the script's version line, for example <c>bash</c>.</param>
/// <param name="Description">The help text of the subcommand.</param>
/// <param name="LoadInfo">
/// The information line written after the script when standard output is a terminal: how to load it in every new shell.
/// </param>
/// <param name="Body">The script after its version line, ASCII, starting with the comment line <c>#</c>.</param>
internal sealed record ShellScript(
    CompletionShell Shell,
    string Name,
    string DisplayName,
    string Description,
    string LoadInfo,
    string Body)
{
    /// <summary>
    /// The script as <c>kyberware completion &lt;shell&gt;</c> prints it: for zsh the line <c>#compdef kyberware</c>
    /// first, then the version line <c># Kyberware CLI &lt;version&gt;: shell completion for &lt;DisplayName&gt;.</c>,
    /// then <see cref="Body"/>; <c>\n</c> line endings on every operating system and exactly one final <c>\n</c>.
    /// </summary>
    /// <param name="version">The product version, for example <c>1.0.0-a1</c>.</param>
    /// <returns>The script text.</returns>
    /// <remarks>
    /// The line endings are normalized whatever the source file was checked out with, so a CRLF checkout cannot break
    /// the bash, zsh or fish script.
    /// </remarks>
    public string Render(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        string header = Shell == CompletionShell.Zsh ? "#compdef kyberware\n" : string.Empty;
        string text = header + "# Kyberware CLI " + version + ": shell completion for " + DisplayName + ".\n" + Body;
        return text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
    }
}
