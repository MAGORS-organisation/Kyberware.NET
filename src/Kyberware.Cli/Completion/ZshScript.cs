namespace Kyberware.Cli.Completion;

/// <summary>
/// The completion script for zsh 5.0 and later, after the <c>#compdef kyberware</c> line and the version line that
/// <see cref="ShellScript.Render(string)"/> writes first.
/// </summary>
/// <remarks>
/// <para>
/// The line is rebuilt from <c>words</c> (as typed, quotes included) and <c>PREFIX</c>, with the opening quote from
/// <c>compstate[quote]</c>, starting after the program word: leading <c>NAME=value</c> and <c>env</c> words are skipped,
/// and a word that is not <c>kyberware</c> or <c>kyberware.exe</c> (with or without a path) after them stops completion
/// before anything runs.
/// </para>
/// <para>
/// <c>_describe -V</c> puts the candidates in an unsorted group, so zsh keeps the CLI's order; a <c>:</c> in a value is
/// escaped as <c>\:</c> for <c>_describe</c>. The final block supports loading by <c>source</c> (registration with
/// <c>compdef</c>) and autoloading from <c>$fpath</c> (the file body runs as <c>_kyberware</c>).
/// </para>
/// </remarks>
internal static class ZshScript
{
    /// <summary>
    /// The script body: ASCII, <c>\n</c> line endings, starting with the comment line <c>#</c>. It holds
    /// <see cref="CompletionDirective.Token"/> exactly once.
    /// </summary>
    public const string Body = """
        #
        # Load it in this shell:
        #   source <(kyberware completion zsh)
        # Load it in every new shell: add that line to ~/.zshrc, after the line that runs compinit
        #   (autoload -Uz compinit && compinit; Oh My Zsh runs it for you).
        # Or save it once in a directory of $fpath, which compinit then loads by itself:
        #   mkdir -p ~/.zfunc && kyberware completion zsh > ~/.zfunc/_kyberware
        #   and in ~/.zshrc, before compinit: fpath=(~/.zfunc $fpath)
        #
        # Each Tab runs kyberware, which answers from its own commands and the profiles saved
        # on this computer. It never contacts a Kyberware server.

        _kyberware() {
          setopt localoptions extendedglob
          local -i first=1
          while (( first < CURRENT )) && [[ $words[first] == (env|[A-Za-z_][A-Za-z0-9_]#=*) ]]; do
            (( first++ ))
          done
          (( first < CURRENT )) && [[ ${(Q)words[first]} == (*/|)kyberware(|.exe) ]] || return 1

          local program
          program=$(whence -p "${(Q)words[first]}") || program=$(whence -p kyberware) || return 1

          local current=$PREFIX
          [[ -n $compstate[quote] ]] && current=$compstate[quote]$PREFIX
          local line="kyberware ${(j: :)words[first+1,CURRENT-1]} $current"

          local output
          output=$("$program" '[complete:v1]' "$line" 2>/dev/null) || return 1

          local -a candidates
          local entry value files=
          for entry in "${(@f)output}"; do
            entry=${entry%$'\r'}
            case $entry in
              (:files) files=1 ;;
              (''|:*) ;;
              (*)
                value=${entry%%$'\t'*}
                value=${value//:/\\:}
                if [[ $entry == *$'\t'* ]]; then
                  candidates+=("$value:${entry#*$'\t'}")
                else
                  candidates+=("$value")
                fi
                ;;
            esac
          done

          if (( ${#candidates} )); then
            _describe -V 'kyberware' candidates
          elif [[ -n $files ]]; then
            _files
          else
            return 1
          fi
        }

        if [[ $funcstack[1] == _kyberware ]]; then
          _kyberware "$@"
        elif (( $+functions[compdef] )); then
          compdef _kyberware kyberware kyberware.exe
        else
          print -u2 'kyberware: zsh completion needs compinit. Add `autoload -Uz compinit && compinit` to ~/.zshrc before the line that loads it.'
        fi
        """;
}
