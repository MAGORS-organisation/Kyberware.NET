using System.CommandLine;
using System.Runtime.ExceptionServices;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// <c>kyberware webhooks deliveries replay-dead</c>: sends the given-up deliveries of the active webhooks again, in
/// batches of 100 (<see cref="DeadDeliveryReplayer"/>), at most <c>--limit</c> per run, newest first. A failure or
/// Ctrl+C after some batches says how many deliveries were sent again before.
/// </summary>
internal static class DeliveryReplayDeadCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Send the given-up deliveries of the active webhooks again.";

    /// <summary>The most deliveries one run sends again, and the default of <c>--limit</c>.</summary>
    public const int MaxLimit = 10000;

    /// <summary>This command as a hint names it.</summary>
    private const string ThisCommand = "kyberware webhooks deliveries replay-dead";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Option<string?> webhook = WebhookArgument.CreateOption("Send again only the given-up deliveries of this webhook.");
        Option<int?> limit = new("--limit")
        {
            Description = "Send at most this many deliveries again, from 1 to 10000, newest first. Default: 10000.",
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };

        Command replayDead = new("replay-dead", Description);
        replayDead.Options.Add(webhook);
        replayDead.Options.Add(limit);
        replayDead.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token =>
                {
                    // The options are checked before the profile is read: a usage error needs no server.
                    int? count = parse.GetValue(limit);
                    if (count is < 1 or > MaxLimit)
                    {
                        throw new CliException("--limit must be between 1 and 10000.", ExitCodes.Usage);
                    }

                    string? text = parse.GetValue(webhook);
                    WebhookReference? reference = text is null ? null : WebhookReference.Parse(text);
                    return RunAsync(context, reference, count ?? MaxLimit, token);
                },
                cancellationToken);
        });
        return replayDead;
    }

    /// <summary>Sends the given-up deliveries again and reports the run.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The webhook <c>--webhook</c> names, or <see langword="null"/>.</param>
    /// <param name="limit">The most deliveries to send again.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        WebhookReference? reference,
        int limit,
        CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        WebhookResponse? webhook = null;
        if (reference is not null)
        {
            webhook = await new WebhookLookup(api, AccessDenied.ChangeWebhooks).ResolveAsync(reference, cancellationToken);
            if (!webhook.IsActive)
            {
                throw new CliException(
                    "Webhook " + WebhookText.Label(webhook) + " was removed, so its given-up deliveries cannot be sent again.",
                    ExitCodes.InvalidData,
                    "Replays reach only active webhooks; `kyberware webhooks list` shows them.");
            }
        }

        DeadDeliveryReplayer replayer = new(api, context.Verbose ? context.WriteVerbose : null);
        DeadReplayOutcome outcome = await replayer.RunAsync(webhook?.Id, limit, cancellationToken);
        int count = outcome.DeliveryIds.Count;
        string again = webhook is null ? ThisCommand : ThisCommand + " --webhook " + ShortId.Of(webhook.Id);

        if (outcome.Stop == DeadReplayStop.Cancelled)
        {
            if (count == 0 && outcome.Failure is { } cancelled)
            {
                ExceptionDispatchInfo.Throw(cancelled);
            }

            throw new CliException(
                "The command was cancelled after " + QueuedCount(count) + " queued again.",
                ExitCodes.Cancelled,
                "Run `" + again + "` again to send the rest.",
                outcome.Failure);
        }

        if (outcome.Stop == DeadReplayStop.Failed && outcome.Failure is { } failure)
        {
            if (count > 0)
            {
                context.Output.Warning(QueuedCount(count) + " queued again before this failed.");
            }

            if (failure is KyberwareApiException { StatusCode: 403 } refused)
            {
                throw AccessDenied.ChangeWebhooks(refused);
            }

            ExceptionDispatchInfo.Throw(failure);
        }

        if (context.IsMachineFormat)
        {
            WebhookDeliveryReplayResponse document = new() { ReplayedCount = count, DeliveryIds = outcome.DeliveryIds };
            context.Output.WriteDetails(document, DeliveryColumns.ReplayRow(document));
        }

        if (count == 0)
        {
            context.Output.Info(webhook is null
                ? "There are no given-up deliveries of active webhooks to send again."
                : "Webhook " + WebhookText.Label(webhook) + " has no given-up deliveries to send again.");
            return ExitCodes.Success;
        }

        context.Output.Success(
            (count == 1 ? "1 given-up delivery" : DisplayFormat.Count(count) + " given-up deliveries") + " queued again"
                + (webhook is null ? "." : " for " + WebhookText.Address(webhook) + "."));
        context.Output.Info("Check how they went with `kyberware webhooks deliveries list`.");

        if (outcome.Stop == DeadReplayStop.LimitReached)
        {
            context.Output.Info("More given-up deliveries may remain; run `" + again + "` again.");
        }
        else if (outcome.Stop == DeadReplayStop.Repeated)
        {
            context.Output.Warning(
                "Some deliveries were given up again while this command ran, so it stopped: their endpoint still refuses them.");
            context.Output.Info(
                "See how the endpoint answers with `kyberware webhooks test " + (webhook is null ? "<webhook>" : ShortId.Of(webhook.Id)) + "`.");
        }

        return ExitCodes.Success;
    }

    /// <summary>A number of given-up deliveries with its verb: <c>1 given-up delivery was</c>, <c>3 given-up deliveries were</c>.</summary>
    /// <param name="count">The number.</param>
    /// <returns>The words.</returns>
    private static string QueuedCount(int count) =>
        count == 1 ? "1 given-up delivery was" : DisplayFormat.Count(count) + " given-up deliveries were";
}
