using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspace show</c>: the workspace of the credential in use (<c>GET /api/v1/tenants/me</c>)
/// with its name, slug, whole id, status, consent mode and its meaning, and creation time.
/// </summary>
/// <remarks>
/// Nothing nudges towards the consent mode <c>full</c>: the narrow default is deliberate, and
/// <c>workspace edit --help</c> names the mode deferred deep linking needs.
/// </remarks>
internal sealed class WorkspaceShowCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Show the workspace: its name, slug, status and consent mode.";

    /// <summary>Builds <c>kyberware workspace show</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command command = new("show", Description);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Shows the workspace.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        TenantResponse workspace = await WorkspaceResolver.GetOwnAsync(api, cancellationToken);

        WorkspaceColumns.WriteDocument(context.Output, workspace, context.LocalTimeZone);
        return ExitCodes.Success;
    }
}
