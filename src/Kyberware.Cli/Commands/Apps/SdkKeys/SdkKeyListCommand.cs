using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// <c>kyberware apps sdk-keys list &lt;app&gt;</c>: the SDK keys of an app, newest first, revoked keys
/// included (<c>GET /api/v1/apps/{id}/sdk-keys</c>). Only prefixes are shown; the server keeps no secret.
/// </summary>
internal sealed class SdkKeyListCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the SDK keys of an app, newest first.";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary>Builds <c>kyberware apps sdk-keys list</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SdkKeyListCommand list = new();
        Command command = new("list", Description);
        command.Arguments.Add(list._app);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => list.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Lists the keys.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_app) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ReadApps), reference, cancellationToken);

        PagedResponse<SdkKeyResponse> page;
        try
        {
            page = await api.GetAsync<PagedResponse<SdkKeyResponse>>(AppApi.SdkKeys(app.Id), null, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ReadApps(ex);
        }

        string shown = AppDisplay.Reference(app, all);
        IReadOnlyList<Column<SdkKeyResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? SdkKeyColumns.Csv
            : SdkKeyColumns.Table(context.LocalTimeZone);
        context.Output.WriteList(
            page.Items,
            columns,
            "App " + shown + " has no SDK keys yet. Create one with `kyberware apps sdk-keys create " + shown + "`.");
        return ExitCodes.Success;
    }
}
