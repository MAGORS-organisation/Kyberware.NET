namespace Kyberware.Cli.Completion;

/// <summary>
/// The completion script for bash 3.2 and later, after the version line that <see cref="ShellScript.Render(string)"/>
/// writes first.
/// </summary>
/// <remarks>
/// <para>
/// <c>_kyberware</c> takes the program from <c>$1</c>, the command word bash completes for, removes leading blanks,
/// <c>NAME=value</c> and <c>env</c> words from <c>COMP_LINE</c> up to the cursor and runs nothing unless the program word
/// follows them, so a key typed before the program never reaches the helper's arguments. bash replaces only the part
/// of the word after its last <c>COMP_WORDBREAKS</c> character, so that many characters are cut from each candidate.
/// </para>
/// <para>
/// <c>-o default</c> gives file names after <c>:files</c> or when the CLI cannot run; <c>compopt +o default</c> (bash 4
/// and later) suppresses them when the CLI answered nothing; <c>compopt -o nosort</c> (bash 4.4 and later, set from
/// inside the function because <c>complete -o nosort</c> would fail the registration on older bash) keeps the CLI's
/// order. Descriptions are dropped: bash cannot show them.
/// </para>
/// </remarks>
internal static class BashScript
{
    /// <summary>
    /// The script body: ASCII, <c>\n</c> line endings, starting with the comment line <c>#</c>. It holds
    /// <see cref="CompletionDirective.Token"/> exactly once.
    /// </summary>
    public const string Body = """
        #
        # Load it in this shell:
        #   eval "$(kyberware completion bash)"
        # Load it in every new shell: add that line to ~/.bashrc (on macOS, to ~/.bash_profile).
        # With bash-completion 2 installed, you can save it once instead:
        #   mkdir -p ~/.local/share/bash-completion/completions
        #   kyberware completion bash > ~/.local/share/bash-completion/completions/kyberware
        #
        # Each Tab runs kyberware, which answers from its own commands and the profiles saved
        # on this computer. It never contacts a Kyberware server.

        _kyberware()
        {
            local program
            program=$(type -P -- "$1" 2>/dev/null) || program=$(type -P kyberware 2>/dev/null) || return 0

            local line="${COMP_LINE:0:COMP_POINT}"
            local skip='^[[:space:]]*((env|[A-Za-z_][A-Za-z0-9_]*=[^[:space:]]*)[[:space:]]+)*'
            [[ $line =~ $skip ]] && line="${line:${#BASH_REMATCH[0]}}"
            case $line in
                "$1" | "$1"[[:space:]]*) line="kyberware${line:${#1}}" ;;
                *) compopt +o default 2>/dev/null; return 0 ;;
            esac

            local output
            output=$("$program" '[complete:v1]' "$line" 2>/dev/null) || return 0

            local word="${line##*[[:space:]]}" prefix="" i
            for (( i = ${#word} - 1; i >= 0; i-- )); do
                if [[ $COMP_WORDBREAKS == *"${word:i:1}"* ]]; then
                    prefix="${word:0:i+1}"
                    break
                fi
            done

            local entry files=""
            COMPREPLY=()
            while IFS= read -r entry; do
                entry="${entry%$'\r'}"
                case $entry in
                    :files) files=1 ;;
                    "" | :*) ;;
                    *)
                        entry="${entry%%$'\t'*}"
                        if [[ $entry == "$prefix"* ]]; then COMPREPLY+=("${entry:${#prefix}}"); else COMPREPLY+=("$entry"); fi
                        ;;
                esac
            done <<< "$output"

            if (( ${#COMPREPLY[@]} )); then
                compopt -o nosort 2>/dev/null
            elif [[ -z $files ]]; then
                compopt +o default 2>/dev/null
            fi
            return 0
        }

        complete -o default -F _kyberware kyberware kyberware.exe
        """;
}
