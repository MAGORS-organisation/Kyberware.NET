namespace Kyberware.Cli.Completion;

/// <summary>
/// The completion script for fish 3.0 and later, after the version line that <see cref="ShellScript.Render(string)"/>
/// writes first.
/// </summary>
/// <remarks>
/// <c>commandline -cp</c> is the current process up to the cursor, raw, in every fish 3 and 4 release. The script removes
/// leading <c>NAME=value</c> and <c>env</c> words, takes the first run of non-blanks that is left as the program word and
/// runs nothing unless it is <c>kyberware</c> or <c>kyberware.exe</c>, with or without a path. fish reads
/// <c>value&lt;TAB&gt;description</c> natively; <c>-f</c> turns file names off except after <c>:files</c>, and
/// <c>--keep-order</c> keeps the CLI's order.
/// </remarks>
internal static class FishScript
{
    /// <summary>
    /// The script body: ASCII, <c>\n</c> line endings, starting with the comment line <c>#</c>. It holds
    /// <see cref="CompletionDirective.Token"/> exactly once.
    /// </summary>
    public const string Body = """
        #
        # Load it in this shell:
        #   kyberware completion fish | source
        # Load it in every new shell: save it once where fish looks for completions:
        #   kyberware completion fish > ~/.config/fish/completions/kyberware.fish
        #
        # Each Tab runs kyberware, which answers from its own commands and the profiles saved
        # on this computer. It never contacts a Kyberware server.

        function __kyberware_complete
            set -l line (commandline -cp)
            set line (string replace -r -- '^\s*(?:(?:env|[A-Za-z_][A-Za-z0-9_]*=\S*)\s+)*' '' "$line")
            set -l first (string match -r -- '^\S+' "$line")
            string match -qr -- '(?:^|[/\\\\])kyberware(?:\.exe)?$' "$first"
            or return
            set -l program (command -s -- $first 2>/dev/null)
            or set program (command -s kyberware 2>/dev/null)
            or return
            set -l files
            for entry in ($program '[complete:v1]' "$line" 2>/dev/null)
                switch $entry
                    case ':files'
                        set files 1
                    case '' ':*'
                    case '*'
                        printf '%s\n' $entry
                end
            end
            if set -q files[1]
                __fish_complete_path (commandline -ct)
            end
        end

        complete -c kyberware -f --keep-order -a '(__kyberware_complete)'
        complete -c kyberware.exe -f --keep-order -a '(__kyberware_complete)'
        """;
}
