using System.CommandLine;

using Kyberware.Cli.Completion;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Completion;

/// <summary>
/// <c>kyberware completion powershell|bash|zsh|fish</c>: prints the completion script of a shell.
/// </summary>
/// <remarks>
/// No sign-in, no server, no configuration: the command never resolves a profile, reads <c>config.json</c> or a
/// credential store, or sends a request, so it works before <c>kyberware login</c> and with a corrupt
/// <c>config.json</c>. The script goes to standard output raw, never through Spectre, so nothing is wrapped or read as
/// markup.
/// </remarks>
internal static class CompletionScriptCommand
{
    /// <summary>The message when a machine format is asked for.</summary>
    internal const string MachineFormatMessage =
        "The completion script is plain text, so it cannot be combined with --json or --output.";

    /// <summary>Builds the subcommand of a shell.</summary>
    /// <param name="shell">The script of the shell.</param>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(ShellScript shell, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(services);

        Command command = new(shell.Name, shell.Description);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token => WriteAsync(context, shell, services.Stdout, token),
                cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// Writes the script: refuses a machine format (exit 2, nothing on standard output), writes
    /// <see cref="ShellScript.Render(string)"/> to standard output and flushes, then, only when standard output is a
    /// terminal, the information line that tells how to load the script in every new shell.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="shell">The script of the shell.</param>
    /// <param name="stdout">Standard output as text, written to directly.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    /// <exception cref="CliException">
    /// <c>--json</c> or <c>--output json|yaml|csv</c> was given (exit code <see cref="ExitCodes.Usage"/>), or standard output
    /// cannot be written (<see cref="LocalFiles.StandardOutputFailed"/>).
    /// </exception>
    internal static async Task<int> WriteAsync(
        CliContext context,
        ShellScript shell,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(stdout);

        // A script has no structured form, and ignoring the format silently would hide a mistake in a script.
        if (context.IsMachineFormat)
        {
            throw new CliException(
                MachineFormatMessage,
                ExitCodes.Usage,
                "Run `kyberware completion " + shell.Name + "` without --json and --output.");
        }

        try
        {
            await stdout.WriteAsync(shell.Render(CliApplication.ProductVersion).AsMemory(), cancellationToken);
            await stdout.FlushAsync(cancellationToken);
        }
        catch (IOException ex)
        {
            throw LocalFiles.StandardOutputFailed("completion script", ex);
        }

        // Piped output is the script alone; a person at a terminal also learns how to keep it.
        if (!context.Environment.IsOutputRedirected)
        {
            context.Output.Info(shell.LoadInfo);
        }

        return ExitCodes.Success;
    }
}
