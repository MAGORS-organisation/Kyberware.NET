using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps.SdkKeys;

/// <summary>
/// <c>kyberware apps sdk-keys revoke &lt;app&gt; &lt;key&gt;</c>: revokes an SDK key
/// (<c>DELETE /api/v1/apps/{id}/sdk-keys/{key_id}</c>). Apps that ship the key can no longer use the
/// SDK endpoints and this cannot be undone, so in a terminal the user types the prefix to confirm;
/// <c>--yes</c> skips the question, and without a terminal <c>--yes</c> is required.
/// </summary>
/// <remarks>
/// <para>
/// A key that is already revoked is left alone. The revocation takes effect at once, so no timing note
/// follows the success line.
/// </para>
/// <para>
/// A whole key given as the argument is used as its prefix, with a warning that it is now in the shell
/// history; when the command then ends without revoking it (declined, not found, refused), a further
/// warning says to revoke it wherever it still works.
/// </para>
/// </remarks>
internal sealed class SdkKeyRevokeCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Revoke an SDK key. Asks you to type its prefix unless --yes is given.";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary>The <c>&lt;key&gt;</c> argument.</summary>
    private readonly Argument<string?> _key = new("key")
    {
        Description = "The SDK key: its prefix or id.",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Builds <c>kyberware apps sdk-keys revoke</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SdkKeyRevokeCommand revoke = new();
        Command command = new("revoke", Description);
        command.Arguments.Add(revoke._app);
        command.Arguments.Add(revoke._key);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => revoke.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Revokes the key after the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_app) ?? string.Empty;
        SdkKeyLookup lookup = SdkKeyLookup.Parse(context.Parse.GetValue(_key) ?? string.Empty);
        if (lookup.IsWholeKey)
        {
            context.Output.Warning(lookup.WholeKeyWarning);
        }

        // Set once the command has said what became of the key, so a whole key that was not revoked
        // gets the history warning before any error.
        bool settled = false;
        try
        {
            int exitCode = await RevokeAsync(context, reference, lookup, cancellationToken);
            settled = true;
            return exitCode;
        }
        finally
        {
            if (lookup.IsWholeKey && !settled)
            {
                context.Output.Warning(SdkKeyLookup.HistoryWarning);
            }
        }
    }

    /// <summary>Finds the app and the key, asks, and revokes the key.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;app&gt;</c> argument as typed.</param>
    /// <param name="lookup">The <c>&lt;key&gt;</c> argument, read.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RevokeAsync(
        CliContext context,
        string reference,
        SdkKeyLookup lookup,
        CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ChangeApps), reference, cancellationToken);
        string shown = AppDisplay.Reference(app, all);
        SdkKeyResponse key = await lookup.FindAsync(api, app, shown, cancellationToken);

        if (!key.IsActive)
        {
            WriteResult(context, key, revoked: true);
            context.Output.Info("SDK key " + key.Prefix + " of " + shown + " is already revoked.");
            return ExitCodes.Success;
        }

        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            "revoke SDK key " + key.Prefix + " of " + AppDisplay.Title(app)
                + " (apps that ship it can no longer use the Kyberware SDK endpoints; this cannot be undone)",
            Confirmation.IsTypeable(key.Prefix) ? key.Prefix : key.Id.ToString("D", CultureInfo.InvariantCulture),
            "Revoking SDK key " + key.Prefix,
            "revoke",
            cancellationToken);
        if (!confirmed)
        {
            if (lookup.IsWholeKey)
            {
                context.Output.Warning(SdkKeyLookup.HistoryWarning);
            }

            WriteResult(context, key, revoked: false);
            context.Output.Info("SDK key " + key.Prefix + " was kept.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, AppApi.SdkKey(app.Id, key.Id), IdempotencyKeys.New(), cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeApps(ex);
        }

        WriteResult(context, key, revoked: true);
        context.Output.Success("SDK key " + key.Prefix + " of " + shown + " revoked.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="SdkKeyRevokeResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="key">The key.</param>
    /// <param name="revoked">Whether the key is revoked now.</param>
    private static void WriteResult(CliContext context, SdkKeyResponse key, bool revoked)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new SdkKeyRevokeResult(key.Id, key.AppId, key.Prefix, revoked));
        }
    }
}
