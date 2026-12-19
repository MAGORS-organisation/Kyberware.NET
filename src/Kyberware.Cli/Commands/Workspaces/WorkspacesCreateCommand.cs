using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Workspaces;

/// <summary>
/// <c>kyberware workspaces create &lt;slug&gt;</c>: creates a workspace (<c>POST /api/v1/tenants</c>). Only the
/// instance operator may create workspaces.
/// </summary>
/// <remarks>
/// <para>
/// The slug is folded as the server folds it and sent folded; the CLI says when that differs from what was
/// typed. The name defaults to the slug; a consent mode that is not given is left to the server's setting.
/// </para>
/// <para>
/// No route issues an API key into another workspace, so the new workspace can be entered only with single
/// sign-on; the table says so and names the claims the identity provider's tokens need.
/// </para>
/// <para>
/// The request carries an idempotency key and keeps the full retry policy. When it ends without an answer
/// (no answer after the retries, or Ctrl+C), the workspace may exist all the same, and the hint says how to
/// see; a repeat with a new command then gets "the slug is taken".
/// </para>
/// </remarks>
internal sealed class WorkspacesCreateCommand
{
    /// <summary>The description of the command in help.</summary>
    internal const string Description = "Create a workspace.";

    /// <summary>The action of the operator refusal.</summary>
    internal const string OperatorAction = "create workspaces";

    /// <summary>The <c>&lt;slug&gt;</c> argument.</summary>
    private readonly Argument<string?> _slug = WorkspaceArgument.NewSlug();

    /// <summary><c>--name</c> and <c>--consent-mode</c>.</summary>
    private readonly WorkspaceOptions _options = new(create: true);

    /// <summary>Builds <c>kyberware workspaces create</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkspacesCreateCommand create = new();
        Command command = new("create", Description);
        command.Arguments.Add(create._slug);
        create._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => create.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Creates the workspace.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ParseResult parse = context.Parse;
        string typed = parse.GetValue(_slug) ?? string.Empty;
        string slug = WorkspaceInputs.ParseSlug(typed);
        string? name = _options.ReadName(parse);
        string? consentMode = _options.ReadConsentMode(parse);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        CreateTenantRequest request = new() { Slug = slug, Name = name ?? slug, ConsentMode = consentMode };
        TenantResponse created = await SendAsync(api, request, cancellationToken);

        string shown = WorkspaceDisplay.Slug(created);
        context.Output.Success("Workspace " + shown + " created.");
        if (!string.Equals(slug, typed.Trim(), StringComparison.Ordinal))
        {
            context.Output.Info("The slug is stored as " + shown + ".");
        }

        WorkspaceColumns.WriteDocument(context.Output, created, context.LocalTimeZone);
        if (!context.IsMachineFormat)
        {
            context.Output.Info(
                shown + " has no API key yet, and none can be made from here: an API key creates keys only in its own workspace.");
            context.Output.Info(
                "People sign in to " + shown + " with single sign-on (`kyberware login --sso`): the identity provider's tokens must name "
                    + shown + " or its id in the workspace claim and a role in the role claim (kyberware_tenant and kyberware_role unless"
                    + " the server sets other names).");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Sends <c>POST /api/v1/tenants</c> with a fresh idempotency key and words the failures of this route.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="request">The body.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The created workspace.</returns>
    /// <exception cref="CliException">
    /// The caller is not the instance operator (exit code 4); the slug is taken (M12) or the server allows only
    /// one workspace (M13), exit code 5; or the request ended without an answer, so the workspace may exist (exit
    /// code 1, or 130 when it was cancelled).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal, for example 400 for a value the server does not accept.</exception>
    private static async Task<TenantResponse> SendAsync(
        KyberwareApiClient api,
        CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await api.SendAsync<CreateTenantRequest, TenantResponse>(
                HttpMethod.Post,
                WorkspaceApi.Tenants,
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(OperatorAction, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409 && ex.Problem?.Type == ProblemTranslator.TenantSlugTaken)
        {
            throw WorkspaceProblems.SlugTaken(request.Slug, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409 && ex.Problem?.Type == ProblemTranslator.SingleTenantLimit)
        {
            throw WorkspaceProblems.SingleWorkspace(ex);
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.ServerError && !ex.IsRedirect && !ex.RequestNotSent)
        {
            // No answer after the retries: the server may have created the workspace all the same.
            throw WorkspaceProblems.MaybeCreated(ex, request.Slug);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl+C while the request was under way: the server may have created the workspace all the same.
            throw WorkspaceProblems.MaybeCreated(ex, request.Slug);
        }
    }
}
