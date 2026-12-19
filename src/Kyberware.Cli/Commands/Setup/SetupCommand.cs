using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// <c>kyberware setup</c>: sets the workspace up step by step at the terminal, asking a question per
/// step that is still open (part 6 spec §1.22): domain, DNS check, app, first link and SDK key.
/// </summary>
/// <remarks>
/// <para>
/// Setup only works at a terminal and only for people: without one, or with a machine format, it stops
/// with exit code 2 before the profile is resolved and before any request. It never reads standard
/// input outside <see cref="IUserPrompt"/>. <c>--yes</c> has no effect: no step is destructive.
/// </para>
/// <para>
/// Ctrl+C at a question or during a wait stops it with exit code 130; what was done stays done, and
/// running setup again continues from the state it reads then (<see cref="SetupWizard"/>).
/// </para>
/// </remarks>
internal static class SetupCommand
{
    /// <summary>The failure without a terminal.</summary>
    public const string NoTerminalMessage = "`kyberware setup` asks questions, and there is no terminal to ask in.";

    /// <summary>The hint without a terminal: the commands that do the steps.</summary>
    public const string NoTerminalHint =
        "Run the steps as commands instead: `kyberware domains add <host>`, `kyberware domains verify <host>`, "
        + "`kyberware apps add ios <bundle-id> --team-id <team-id>` or `kyberware apps add android <package-name> --fingerprint <sha256>`, "
        + "`kyberware links create <url>`. `kyberware status` shows what is left.";

    /// <summary>The failure with <c>--json</c> or <c>--output json|yaml|csv</c>.</summary>
    public const string MachineFormatMessage =
        "`kyberware setup` has no machine-readable output; it asks questions and prints its progress for people.";

    /// <summary>The hint with a machine format.</summary>
    public const string MachineFormatHint = "For a machine-readable overview use `kyberware status --json`.";

    /// <summary>The failure after Ctrl+C.</summary>
    public const string StoppedMessage = "Setup was stopped.";

    /// <summary>The hint after Ctrl+C.</summary>
    public const string StoppedHint = "What is done stays done; run `kyberware setup` again to continue.";

    /// <summary>Sets the action of <c>kyberware setup</c>.</summary>
    /// <param name="command">The <c>setup</c> command.</param>
    /// <param name="services">The services the command runs with.</param>
    public static void Configure(Command command, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(services);

        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
    }

    /// <summary>Checks the terminal and the format, then runs the steps.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The exit code: 0 once the steps ran, also when some were skipped or a check failed.</returns>
    /// <exception cref="CliException">
    /// No terminal or a machine format (exit code <see cref="ExitCodes.Usage"/>); Ctrl+C
    /// (<see cref="StoppedMessage"/>, exit code <see cref="ExitCodes.Cancelled"/>); or a failure that
    /// stops setup, such as a refused key (exit code <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        if (!context.Environment.IsInteractive)
        {
            throw new CliException(NoTerminalMessage, ExitCodes.Usage, NoTerminalHint);
        }

        if (context.IsMachineFormat)
        {
            throw new CliException(MachineFormatMessage, ExitCodes.Usage, MachineFormatHint);
        }

        try
        {
            ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
            KyberwareApiClient api = context.CreateApiClient(profile);
            SetupWizard wizard = new(context, profile, api);
            return await wizard.RunAsync(cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new CliException(StoppedMessage, ExitCodes.Cancelled, StoppedHint, ex);
        }
    }
}
