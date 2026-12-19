using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>
/// <c>kyberware abuse release &lt;link-id&gt;</c>: returns a quarantined link of any workspace to service
/// (<c>POST /api/v1/admin/links/{id}/quarantine/release</c>); the instance operator only. The server answers 204
/// also for a link that is not quarantined, so the success line states the resulting state.
/// </summary>
/// <remarks>
/// In a terminal the command asks first, naming the workspace and the open reports of the link
/// (<see cref="QuarantineQuestion"/>): a mistyped id would return another workspace's withdrawn, possibly harmful
/// link to service. With <c>--yes</c> or without a terminal nothing is read before the request.
/// </remarks>
internal sealed class AbuseReleaseCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description =
        "Return a quarantined link to service. Asks first unless --yes is given. Instance operator only.";

    /// <summary>The <c>&lt;link-id&gt;</c> argument.</summary>
    private readonly Argument<string?> _linkId = LinkIdArgument.Create();

    /// <summary><c>--reason &lt;text&gt;</c>.</summary>
    private readonly Option<string?> _reason = QuarantineReasonOption.Create(lifting: true);

    /// <summary>Creates the argument and options.</summary>
    private AbuseReleaseCommand()
    {
    }

    /// <summary>Builds <c>kyberware abuse release</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AbuseReleaseCommand release = new();
        Command command = new("release", Description);
        command.Arguments.Add(release._linkId);
        command.Options.Add(release._reason);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => release.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Releases the link after the question.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        long linkId = AbuseInputs.ParseLinkId(context.Parse.GetValue(_linkId));
        string reason = AbuseInputs.ParseReason(context.Parse.GetValue(_reason), lifting: true);
        string id = linkId.ToString(CultureInfo.InvariantCulture);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        string question = !context.AssumeYes && context.Environment.IsInteractive
            ? await QuarantineQuestion.BuildAsync(context, api, linkId, release: true, cancellationToken)
            : QuarantineQuestion.Text(linkId, [], partial: false, readFailed: true, workspace: null, release: true);
        bool confirmed = await Confirmation.ConfirmAsync(
            context,
            question,
            "Releasing link " + id + " from quarantine",
            "release",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, new ReleaseResult(id, reason, Released: false));
            context.Output.Info("Link " + id + " stays quarantined.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(
                HttpMethod.Post,
                AbuseApi.Release(linkId),
                new QuarantineDecisionRequest { Reason = reason },
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.InstanceOperator(OperatorActions.Release, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw AbuseQuarantineCommand.NoSuchLink(id, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 400)
        {
            throw ProblemTranslator.WithInformativeDetail(ex);
        }

        WriteResult(context, new ReleaseResult(id, reason, Released: true));
        context.Output.Success("Link " + id + " is out of quarantine.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="ReleaseResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="result">The result.</param>
    private static void WriteResult(CliContext context, ReleaseResult result)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(result);
        }
    }
}
