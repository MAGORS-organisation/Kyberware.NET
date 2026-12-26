using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Privacy;

/// <summary>
/// <c>kyberware privacy erase &lt;install-id&gt;</c>: erases the installs, attributions and SDK events one install
/// id left in the workspace (<c>DELETE /api/v1/privacy/installs/{id}</c>), for a data protection request. This
/// cannot be undone, so in a terminal the user types the install id to confirm; <c>--yes</c> skips the question,
/// and without a terminal <c>--yes</c> is required.
/// </summary>
/// <remarks>
/// The erasure is repeat-safe (a repeat answers zeros), so the request keeps the full retry policy, and a lost
/// answer or Ctrl+C says that running the command again is safe. The audit log keeps only the counts. The server
/// replaces the id in its stored webhook deliveries; it cannot reach the copies elsewhere, which the success lines say.
/// </remarks>
internal sealed class PrivacyEraseCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description =
        "Erase the installs, attributions and SDK events of one install id. Asks you to type the id unless --yes is given.";

    /// <summary>The help text of the <c>&lt;install-id&gt;</c> argument.</summary>
    public const string InstallIdDescription = "The install id the Kyberware SDK reported for one installation of your app.";

    /// <summary>The information line after an erasure: what the audit log keeps.</summary>
    internal const string AuditNotice = "The audit log records only these counts, never the install id.";

    /// <summary>The information line after an erasure: where the id is replaced, and what is not erased.</summary>
    internal const string CopiesNotice =
        "The stored webhook deliveries on this server show \"[erased]\" instead of the install id. Copies elsewhere are not erased:"
        + " webhooks that your endpoints received, earlier exports, and SDK events copied to ClickHouse.";

    /// <summary>The information line after an erasure that found nothing, when no lower-case form is suggested.</summary>
    internal const string ExactMatchNotice = "Install ids are matched exactly, upper and lower case included.";

    /// <summary>The message of Ctrl+C during the erasure.</summary>
    internal const string CancelledMessage =
        "The command was cancelled while the erasure was under way, so it is not known whether anything was erased.";

    /// <summary>The <c>&lt;install-id&gt;</c> argument.</summary>
    private readonly Argument<string?> _installId = new("install-id")
    {
        Description = InstallIdDescription,
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Creates the argument.</summary>
    private PrivacyEraseCommand()
    {
    }

    /// <summary>Builds <c>kyberware privacy erase</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        PrivacyEraseCommand erase = new();
        Command command = new("erase", Description);
        command.Arguments.Add(erase._installId);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => erase.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The success line: <c>Erased &lt;i&gt; install(s), &lt;a&gt; attribution(s) and &lt;e&gt; SDK event(s) of install
    /// id &lt;id&gt;.</c>, each count in the singular for 1.
    /// </summary>
    /// <param name="erased">The server's counts.</param>
    /// <param name="display">The install id as shown.</param>
    /// <returns>The line, without its symbol.</returns>
    internal static string Erased(InstallErasureResponse erased, string display)
    {
        ArgumentNullException.ThrowIfNull(erased);

        return "Erased " + Counted(erased.ErasedInstalls, "install") + ", " + Counted(erased.ErasedAttributions, "attribution")
            + " and " + Counted(erased.ErasedSdkEvents, "SDK event") + " of install id " + display + ".";
    }

    /// <summary>Erases the data after the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string installId = InstallIdInput.Parse(context.Parse.GetValue(_installId));
        string display = InstallIdInput.Display(installId);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        string? name = !context.AssumeYes && context.Environment.IsInteractive
            ? await TryReadWorkspaceNameAsync(context, api, cancellationToken)
            : null;
        string place = string.IsNullOrWhiteSpace(name)
            ? "the workspace of this credential on " + profile.Server.Authority
            : "workspace " + TerminalText.Reveal(name);
        bool typeable = Confirmation.IsTypeable(installId);
        string what = typeable
            ? "erase every install, attribution and SDK event of this install id in " + place + " (this cannot be undone)"
            : "erase every install, attribution and SDK event of install id \"" + display + "\", which cannot be typed as shown, in "
                + place + " (this cannot be undone)";
        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            what,
            typeable ? installId : "erase",
            "Erasing the data of install id " + display,
            "erase",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, new PrivacyEraseResult(installId, 0, 0, 0, Erased: false));
            context.Output.Info("Nothing was erased.");
            return ExitCodes.Success;
        }

        InstallErasureResponse erased = await EraseAsync(api, installId, cancellationToken);

        WriteResult(
            context,
            new PrivacyEraseResult(installId, erased.ErasedInstalls, erased.ErasedAttributions, erased.ErasedSdkEvents, Erased: true));
        if (erased.ErasedInstalls > 0 || erased.ErasedAttributions > 0 || erased.ErasedSdkEvents > 0)
        {
            context.Output.Success(Erased(erased, display));
            context.Output.Info(AuditNotice);
            context.Output.Info(CopiesNotice);
        }
        else
        {
            context.Output.Info("No installs, attributions or SDK events are stored for install id " + display + " in this workspace.");
            context.Output.Info(InstallIdInput.LowerCaseSuggestion(installId) is { } lower
                ? "The Kyberware SDKs report install ids in lower case; try `kyberware privacy erase " + lower + "`."
                : ExactMatchNotice);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Sends the erasure. A refusal becomes the erasure's access message; a 400 keeps its translation with a hint;
    /// Ctrl+C and a lost answer say that the outcome is unknown and that running the command again is safe.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="installId">The install id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The server's counts.</returns>
    /// <exception cref="CliException">The erasure failed.</exception>
    private static async Task<InstallErasureResponse> EraseAsync(KyberwareApiClient api, string installId, CancellationToken cancellationToken)
    {
        string again = "`kyberware privacy erase " + InstallIdInput.CommandReference(installId) + "`";
        try
        {
            return await api.SendAsync<InstallErasureResponse>(
                HttpMethod.Delete,
                PrivacyApi.Install(installId),
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.EraseInstallData(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400)
        {
            throw ProblemTranslator.WithHint(ex, InstallIdInput.CopyHint);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new CliException(
                CancelledMessage,
                ExitCodes.Cancelled,
                "Run " + again + " again: it erases whatever is left.",
                ex);
        }
        catch (CliException ex) when (ex.ExitCode == ExitCodes.ServerError && !ex.RequestNotSent)
        {
            string safe = "Running " + again + " again is safe: it erases whatever is left.";
            throw new CliException(
                ex.Message,
                ex.ExitCode,
                string.IsNullOrWhiteSpace(ex.Hint) ? safe : ex.Hint + " " + safe,
                ex);
        }
    }

    /// <summary>
    /// Reads the name of the workspace for the question (<c>GET /api/v1/tenants/me</c>, a 429 waited out). An answer
    /// outside 2xx other than 401 gives no name and writes a <c>--verbose</c> line.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The name, or <see langword="null"/> when it could not be read.</returns>
    private static async Task<string?> TryReadWorkspaceNameAsync(
        CliContext context,
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        try
        {
            TenantResponse workspace = await api.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, cancellationToken, retryOnRateLimit: true);
            return workspace.Name;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode != 401)
        {
            if (context.Verbose)
            {
                context.WriteVerbose(string.Create(CultureInfo.InvariantCulture, $"Could not read the workspace name (HTTP {ex.StatusCode})."));
            }

            return null;
        }
    }

    /// <summary>Writes the <see cref="PrivacyEraseResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="result">The result.</param>
    private static void WriteResult(CliContext context, PrivacyEraseResult result)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(result);
        }
    }

    /// <summary>A count with its noun, singular for 1: <c>1 install</c>, <c>1,204 SDK events</c>.</summary>
    /// <param name="count">The count.</param>
    /// <param name="noun">The noun in the singular.</param>
    /// <returns>The phrase.</returns>
    private static string Counted(int count, string noun) =>
        DisplayFormat.Count(count) + " " + (count == 1 ? noun : noun + "s");
}
