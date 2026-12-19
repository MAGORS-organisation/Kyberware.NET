using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspace edit</c>: changes the name or the consent mode of the workspace of the credential in
/// use. The only route that changes a workspace is the operator's <c>PATCH /api/v1/tenants/{id}</c>, so the
/// server allows this only to the instance operator: in a standard install the owner of the bootstrap
/// workspace <c>default</c>.
/// </summary>
/// <remarks>
/// <para>
/// The workspace is read first (<c>GET /api/v1/tenants/me</c>); only the members that differ from it are sent,
/// and when none does, nothing is. The command makes no pre-check of the operator rule: a 403 on the change
/// becomes the operator refusal.
/// </para>
/// <para>
/// A widened consent mode is checked against the domains, whose own mode can only tighten the workspace's
/// (<see cref="ConsentOverrides"/>): a domain that stays tighter is named in a warning.
/// </para>
/// </remarks>
internal sealed class WorkspaceEditCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description =
        "Change the name or consent mode of the workspace. The server allows this only to the instance operator.";

    /// <summary>The action of the operator refusal.</summary>
    internal const string OperatorAction = "change the workspace";

    /// <summary>The message when no option was given (M7).</summary>
    internal const string NothingToChange = "Nothing to change. Name at least one option, for example --consent-mode full.";

    /// <summary><c>--name</c> and <c>--consent-mode</c>.</summary>
    private readonly WorkspaceOptions _options = new(create: false);

    /// <summary>Builds <c>kyberware workspace edit</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspaceEditCommand edit = new();
        Command command = new("edit", Description);
        edit._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => edit.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Changes the workspace.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        if (parse.GetValue(_options.Name) is null && parse.GetValue(_options.ConsentMode) is null)
        {
            throw new CliException(NothingToChange, ExitCodes.Usage);
        }

        string? name = _options.ReadName(parse);
        string? consentMode = _options.ReadConsentMode(parse);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        TenantResponse current = await WorkspaceResolver.GetOwnAsync(api, cancellationToken);

        WorkspaceChanges changes = WorkspaceChanges.Compare(current, name, consentMode, status: null);
        if (!changes.Any)
        {
            if (context.IsMachineFormat)
            {
                WorkspaceColumns.WriteDocument(context.Output, current, context.LocalTimeZone);
            }

            context.Output.Info("Workspace " + WorkspaceDisplay.Slug(current) + " already has these values, so nothing was saved.");
            return ExitCodes.Success;
        }

        TenantResponse updated = await WorkspaceOperations.UpdateAsync(api, current, changes, OperatorAction, cancellationToken);
        WorkspaceOperations.WriteUpdated(context, updated, changes);

        if (changes.ConsentMode is { } widened)
        {
            await ConsentOverrides.WarnAsync(context, api, current.ConsentMode ?? string.Empty, widened, cancellationToken);
        }

        return ExitCodes.Success;
    }
}
