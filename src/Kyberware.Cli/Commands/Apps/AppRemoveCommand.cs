using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps remove &lt;app&gt;</c>: removes an app (<c>DELETE /api/v1/apps/{id}</c>). The server
/// deletes its SDK keys and the installs and attributions recorded for it, and unpairs its domains.
/// This cannot be undone, so in a terminal the user types the bundle id to confirm; <c>--yes</c> skips
/// the question, and without a terminal <c>--yes</c> is required.
/// </summary>
/// <remarks>
/// The server stores any bundle id, so one may hold characters that cannot be typed back from the
/// question, such as a direction override; the question then shows it revealed and asks for the app id.
/// </remarks>
internal sealed class AppRemoveCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description =
        "Remove an app with its SDK keys, its installs, and their attributions. Asks you to type its bundle id unless --yes is given.";

    /// <summary>What removing an app takes with it, in the question.</summary>
    internal const string Consequences =
        "(this deletes its SDK keys and the installs and attributions recorded for it, and unpairs its domains; this cannot be undone)";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary>Builds <c>kyberware apps remove</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AppRemoveCommand remove = new();
        Command command = new("remove", Description);
        command.Arguments.Add(remove._app);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => remove.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Removes the app after the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_app) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ChangeApps), reference, cancellationToken);

        string shown = AppDisplay.Reference(app, all);
        string bundleId = app.BundleId ?? string.Empty;
        string platform = AppDisplay.PlatformName(app.Platform ?? string.Empty);
        bool typeable = Confirmation.IsTypeable(bundleId);
        string what = typeable
            ? "remove the " + platform + " app " + bundleId + " " + Consequences
            : "remove the " + platform + " app \"" + TerminalText.Reveal(bundleId) + "\", whose bundle id cannot be typed " + Consequences;
        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            what,
            typeable ? bundleId : AppColumns.Id(app),
            "Removing app " + AppDisplay.Title(app),
            "remove",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, app, removed: false);
            context.Output.Info("App " + shown + " was kept.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, AppApi.App(app.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }

        WriteResult(context, app, removed: true);
        context.Output.Success("App " + shown + " removed.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="AppRemoveResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="app">The app.</param>
    /// <param name="removed">Whether it was removed.</param>
    private static void WriteResult(CliContext context, AppResponse app, bool removed)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new AppRemoveResult(app.Id, app.Platform, app.BundleId, removed));
        }
    }
}
