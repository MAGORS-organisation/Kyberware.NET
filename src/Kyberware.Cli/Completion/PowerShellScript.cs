namespace Kyberware.Cli.Completion;

/// <summary>
/// The completion script for PowerShell, Windows PowerShell 5.1 and PowerShell 7 alike, after the version line that
/// <see cref="ShellScript.Render(string)"/> writes first.
/// </summary>
/// <remarks>
/// <para>
/// It registers a native argument completer for <c>kyberware</c> and <c>kyberware.exe</c>. On every Tab the completer runs
/// the program the user typed when it resolves to an application, else the first <c>kyberware</c> on <c>PATH</c>, with
/// <see cref="CompletionDirective.Token"/> and the line from the program word up to the cursor, and turns each answer line
/// into a completion result in the order given, its description as the tool tip.
/// </para>
/// <para>
/// Without <c>PSNativeCommandArgumentPassing</c> (Windows PowerShell 5.1, PowerShell 7.0 to 7.2) or with it set to
/// <c>Legacy</c>, PowerShell does not escape embedded double quotes, so the script escapes them the way
/// <c>CommandLineToArgvW</c> reads them, and leaves a line that ends in a backslash (always a path) to PowerShell's own
/// path completion. <c>$LASTEXITCODE</c> is restored after each run. PowerShell falls back to path completion whenever
/// a native completer returns nothing, so the <c>:files</c> line needs no handling here.
/// </para>
/// </remarks>
internal static class PowerShellScript
{
    /// <summary>
    /// The script body: ASCII, <c>\n</c> line endings, starting with the comment line <c>#</c>. It holds
    /// <see cref="CompletionDirective.Token"/> exactly once.
    /// </summary>
    public const string Body = """
        #
        # Load it in this session:
        #   kyberware completion powershell | Out-String | Invoke-Expression
        # Load it in every new session: add that line to your profile, the file $PROFILE names.
        #   Create the file first if it is missing:
        #   if (-not (Test-Path $PROFILE)) { New-Item -ItemType File -Path $PROFILE -Force }
        # For a faster start, save the script once and dot-source the file from your profile instead:
        #   kyberware completion powershell > "$HOME/.kyberware-completion.ps1"
        #   . "$HOME/.kyberware-completion.ps1"
        #
        # Each Tab runs kyberware, which answers from its own commands and the profiles saved
        # on this computer. It never contacts a Kyberware server.

        Register-ArgumentCompleter -Native -CommandName 'kyberware', 'kyberware.exe' -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)

            $ErrorActionPreference = 'SilentlyContinue'
            $first = $commandAst.CommandElements[0]
            $program = $null
            if ($first -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
                $program = Get-Command -Name $first.Value -CommandType Application | Select-Object -First 1
            }
            if ($null -eq $program) {
                $program = Get-Command -Name 'kyberware' -CommandType Application | Select-Object -First 1
            }
            if ($null -eq $program) { return }

            $text = $commandAst.Extent.Text
            $cursor = $cursorPosition - $commandAst.Extent.StartOffset
            $start = $first.Extent.EndOffset - $commandAst.Extent.StartOffset
            if ($cursor -lt $start) { return }
            if ($cursor -le $text.Length) {
                $line = 'kyberware' + $text.Substring($start, $cursor - $start)
            }
            else {
                $line = 'kyberware' + $text.Substring($start) + (' ' * ($cursor - $text.Length))
            }

            $passing = Get-Variable -Name 'PSNativeCommandArgumentPassing' -ValueOnly
            if ($passing -ne 'Standard' -and $passing -ne 'Windows') {
                if ($line.EndsWith('\')) { return }
                $line = [regex]::Replace($line, '(\\*)"', '$1$1\"')
            }

            $exitCode = $global:LASTEXITCODE
            try { $output = & $program.Source '[complete:v1]' $line 2>$null }
            catch { $output = $null }
            finally { $global:LASTEXITCODE = $exitCode }

            foreach ($entry in $output) {
                if ([string]::IsNullOrEmpty($entry) -or $entry.StartsWith(':')) { continue }
                $value, $tip = $entry -split "`t", 2
                if ([string]::IsNullOrEmpty($tip)) { $tip = $value }
                $type = if ($value.StartsWith('-')) { 'ParameterName' } else { 'ParameterValue' }
                [System.Management.Automation.CompletionResult]::new($value, $value, $type, $tip)
            }
        }
        """;
}
