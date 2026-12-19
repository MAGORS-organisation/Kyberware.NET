namespace Kyberware.Cli.Completion;

/// <summary>The shells <c>kyberware completion</c> prints a script for, in help order.</summary>
internal enum CompletionShell
{
    /// <summary>Windows PowerShell 5.1 and PowerShell 7 on every operating system.</summary>
    PowerShell,

    /// <summary>bash 3.2 and later.</summary>
    Bash,

    /// <summary>zsh 5.0 and later, with <c>compinit</c>.</summary>
    Zsh,

    /// <summary>fish 3.0 and later.</summary>
    Fish,
}
