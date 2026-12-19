namespace Kyberware.Cli.Completion;

/// <summary>The completion scripts of the four shells, with the help texts and load lines of their subcommands.</summary>
internal static class ShellScripts
{
    /// <summary>The scripts in help order: powershell, bash, zsh, fish.</summary>
    public static IReadOnlyList<ShellScript> All { get; } =
    [
        new(
            CompletionShell.PowerShell,
            "powershell",
            "PowerShell (Windows PowerShell 5.1 and PowerShell 7)",
            "Print the completion script for PowerShell. Load it with "
                + "`kyberware completion powershell | Out-String | Invoke-Expression` in your profile.",
            "Load it in every new session: add `kyberware completion powershell | Out-String | Invoke-Expression` "
                + "to your profile ($PROFILE).",
            PowerShellScript.Body),
        new(
            CompletionShell.Bash,
            "bash",
            "bash",
            "Print the completion script for bash. Load it with `eval \"$(kyberware completion bash)\"` in ~/.bashrc.",
            "Load it in every new shell: add `eval \"$(kyberware completion bash)\"` to ~/.bashrc.",
            BashScript.Body),
        new(
            CompletionShell.Zsh,
            "zsh",
            "zsh",
            "Print the completion script for zsh. Load it with `source <(kyberware completion zsh)` in ~/.zshrc, after compinit.",
            "Load it in every new shell: add `source <(kyberware completion zsh)` to ~/.zshrc, after compinit.",
            ZshScript.Body),
        new(
            CompletionShell.Fish,
            "fish",
            "fish",
            "Print the completion script for fish. Save it once with "
                + "`kyberware completion fish > ~/.config/fish/completions/kyberware.fish`.",
            "Load it in every new shell: save it once with "
                + "`kyberware completion fish > ~/.config/fish/completions/kyberware.fish`.",
            FishScript.Body),
    ];

    /// <summary>The script of a shell.</summary>
    /// <param name="shell">The shell.</param>
    /// <returns>Its script.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a known shell.</exception>
    public static ShellScript For(CompletionShell shell)
    {
        foreach (ShellScript script in All)
        {
            if (script.Shell == shell)
            {
                return script;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(shell), shell, "There is no completion script for this shell.");
    }
}
