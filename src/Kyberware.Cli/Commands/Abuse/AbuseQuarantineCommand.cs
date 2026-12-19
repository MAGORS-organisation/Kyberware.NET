using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse quarantine &lt;link-id&gt;</c>: withdraws a link of any workspace from service
/// (<c>POST /api/v1/admin/links/{id}/quarantine</c>); the instance operator only. The link then answers
/// 410 Gone until it is released. The server answers 204 also for a link that is quarantined already, so the
/// success line states the resulting state.
/// </summary>
/// <remarks>
/// In a terminal the command asks first, naming the workspace and the open reports of the link
/// (<see cref="QuarantineQuestion"/>), so a mistyped id does not withdraw another workspace's link on a bare y.
/// With <c>--yes</c> or without a terminal nothing is read before the request.
/// </remarks>
internal sealed class AbuseQuarantineCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description =
        "Withdraw a link of any workspace from service. Asks first unless --yes is given. Instance operator only.";

    /// <summary>The hint of a 404: no link with that id on the server.</summary>
    internal const string NotFoundHint = "`kyberware abuse queue` shows the link id of each report.";

    /// <summary>The <c>&lt;link-id&gt;</c> argument.</summary>
    private readonly Argument<string?> _linkId = LinkIdArgument.Create();

    /// <summary><c>--reason &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _reason = QuarantineReasonOption.Create(lifting: false);

    /// <summary>Creates the argument and options.</summary>
    private AbuseQuarantineCommand()
    {
    }

    /// <summary>Builds <c>kyberware abuse quarantine</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AbuseQuarantineCommand quarantine = new();
        Command command = new("quarantine", Description);
        command.Arguments.Add(quarantine._linkId);
        command.Options.Add(quarantine._reason);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => quarantine.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The exception for a 404: there is no link with the id on the server.</summary>
    /// <param name="id">The link id, canonical.</param>
    /// <param name="cause">The 404.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    internal static CliException NoSuchLink(string id, KyberwareApiException cause) =>
        new("There is no link with the id " + id + " on this server.", ExitCodes.NotFound, NotFoundHint, cause);

    /// <summary>Quarantines the link after the question.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        long linkId = AbuseInputs.ParseLinkId(context.Parse.GetValue(_linkId));
        string reason = AbuseInputs.ParseReason(context.Parse.GetValue(_reason), lifting: false);
        string id = linkId.ToString(CultureInfo.InvariantCulture);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        string question = !context.AssumeYes && context.Environment.IsInteractive
            ? await QuarantineQuestion.BuildAsync(context, api, linkId, release: false, cancellationToken)
            : QuarantineQuestion.Text(linkId, [], partial: false, readFailed: true, workspace: null, release: false);
        bool confirmed = await Confirmation.ConfirmAsync(context, question, "Quarantining link " + id, "quarantine", cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, new QuarantineResult(id, reason, Quarantined: false));
            context.Output.Info("Link " + id + " was not quarantined.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(
                HttpMethod.Post,
                AbuseApi.Quarantine(linkId),
                new QuarantineDecisionRequest { Reason = reason },
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(OperatorActions.Quarantine, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw NoSuchLink(id, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400)
        {
            throw ProblemTranslator.WithInformativeDetail(ex);
        }

        WriteResult(context, new QuarantineResult(id, reason, Quarantined: true));
        context.Output.Success("Link " + id + " is quarantined: it answers 410 Gone until it is released.");
        context.Output.Info("Release it with `kyberware abuse release " + id + " --reason <text>`.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="QuarantineResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="result">The result.</param>
    private static void WriteResult(CliContext context, QuarantineResult result)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(result);
        }
    }
}
