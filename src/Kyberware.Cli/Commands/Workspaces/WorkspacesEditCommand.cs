using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspaces edit &lt;workspace&gt;</c>: changes the name, the consent mode or the status of any
/// workspace of the server (<c>PATCH /api/v1/tenants/{id}</c>). Only the options given change, and only the
/// members that differ are sent. Only the instance operator may change workspaces.
/// </summary>
/// <remarks>
/// <para>
/// <c>--suspend</c> stops every key, sign-in and link of the workspace until it is made active again, so it
/// asks first (y/N) unless <c>--yes</c> is given, and it never suspends the caller's own workspace
/// (<see cref="WorkspaceGuard"/>, before the question and also with <c>--yes</c>). <c>--activate</c> does not ask.
/// A deleted workspace cannot be changed.
/// </para>
/// <para>
/// There is no domain warning here, unlike <c>workspace edit</c>: the domain list a key can read is its own
/// workspace's, not the target's.
/// </para>
/// </remarks>
internal sealed class WorkspacesEditCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Change the name, consent mode or status of a workspace. Only the options you give change.";

    /// <summary>The action of the operator refusal.</summary>
    internal const string OperatorAction = "change workspaces";

    /// <summary>The <c>&lt;workspace&gt;</c> argument.</summary>
    private readonly Argument<string?> _workspace = WorkspaceArgument.Create();

    /// <summary><c>--name</c> and <c>--consent-mode</c>.</summary>
    private readonly WorkspaceOptions _options = new(create: false);

    /// <summary><c>--suspend</c>.</summary>
    private readonly Option<bool> _suspend = new("--suspend")
    {
        Description = "Suspend the workspace: its API keys, SDK keys and sign-ins stop working and its links answer 404 until it is"
            + " active again. Asks first unless --yes is given. Excludes --activate.",
        Arity = ArgumentArity.Zero,
    };

    /// <summary><c>--activate</c>.</summary>
    private readonly Option<bool> _activate = new("--activate")
    {
        Description = "Make a suspended workspace active again. Excludes --suspend.",
        Arity = ArgumentArity.Zero,
    };

    /// <summary>Builds <c>kyberware workspaces edit</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspacesEditCommand edit = new();
        Command command = new("edit", Description);
        command.Arguments.Add(edit._workspace);
        edit._options.AddTo(command);
        command.Options.Add(edit._suspend);
        command.Options.Add(edit._activate);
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
        bool suspend = parse.GetValue(_suspend);
        bool activate = parse.GetValue(_activate);
        if (suspend && activate)
        {
            throw new CliException("Use either --suspend or --activate, not both.", ExitCodes.Usage);
        }

        if (!suspend && !activate && parse.GetValue(_options.Name) is null && parse.GetValue(_options.ConsentMode) is null)
        {
            throw new CliException(WorkspaceEditCommand.NothingToChange, ExitCodes.Usage);
        }

        string? name = _options.ReadName(parse);
        string? consentMode = _options.ReadConsentMode(parse);
        string? status = suspend ? WorkspaceStatus.Suspended : activate ? WorkspaceStatus.Active : null;
        string reference = WorkspaceInputs.ParseReference(parse.GetValue(_workspace) ?? string.Empty);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WorkspaceResolver resolver = new(api, ex => AccessDenied.InstanceOperator(OperatorAction, ex));
        TenantResponse current = await resolver.ResolveAsync(reference, cancellationToken);
        string slug = WorkspaceDisplay.Slug(current);
        if (WorkspaceStatus.IsDeleted(current))
        {
            throw WorkspaceProblems.Deleted(slug);
        }

        WorkspaceChanges changes = WorkspaceChanges.Compare(current, name, consentMode, status);
        if (!changes.Any)
        {
            WriteCurrent(context, current);
            context.Output.Info("Workspace " + slug + " already has these values, so nothing was saved.");
            return ExitCodes.Success;
        }

        if (string.Equals(changes.Status, WorkspaceStatus.Suspended, StringComparison.Ordinal))
        {
            await WorkspaceGuard.CheckAsync(context, api, resolver, current, "suspend", cancellationToken);
            bool confirmed = await Confirmation.ConfirmAsync(
                context,
                "Suspend workspace " + slug + "? Its API keys, SDK keys and sign-ins stop working and its links answer 404 until it is made"
                    + " active again.",
                "Suspending workspace " + slug,
                "suspend",
                cancellationToken);
            if (!confirmed)
            {
                WriteCurrent(context, current);
                context.Output.Info("Workspace " + slug + " was not changed.");
                return ExitCodes.Success;
            }
        }

        TenantResponse updated = await WorkspaceOperations.UpdateAsync(api, current, changes, OperatorAction, cancellationToken);
        WorkspaceOperations.WriteUpdated(context, updated, changes);
        return ExitCodes.Success;
    }

    /// <summary>Writes the workspace as it is in the JSON, YAML and CSV formats, when nothing was changed.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="current">The workspace.</param>
    private static void WriteCurrent(CliContext context, TenantResponse current)
    {
        if (context.IsMachineFormat)
        {
            WorkspaceColumns.WriteDocument(context.Output, current, context.LocalTimeZone);
        }
    }
}
