using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// <c>kyberware webhooks deliveries replay &lt;delivery&gt;</c>: sends one delivery again
/// (<c>POST /api/v1/webhooks/deliveries/{id}/replay</c>). A delivery among the newest ones (<see cref="DeliveryLookup"/>)
/// is checked first: one that was delivered or waits for its first attempt needs no request, and one of a removed webhook
/// cannot be sent again. An older delivery, named by its whole id, goes to the server as it is.
/// </summary>
internal static class DeliveryReplayCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Send one delivery that failed or was given up again.";

    /// <summary>The help text of the <c>&lt;delivery&gt;</c> argument.</summary>
    public const string ArgumentDescription = "The delivery: its id or the last 8 characters of its id.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> delivery = new("delivery")
        {
            Description = ArgumentDescription,
            Arity = ArgumentArity.ExactlyOne,
        };
        Command replay = new("replay", Description);
        replay.Arguments.Add(delivery);
        replay.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, parse.GetValue(delivery), token),
                cancellationToken);
        });
        return replay;
    }

    /// <summary>Sends the delivery again after the checks.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="text">The <c>&lt;delivery&gt;</c> argument as typed.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string? text, CancellationToken cancellationToken)
    {
        DeliveryReference reference = DeliveryReference.Parse(text);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (Guid id, WebhookDeliveryResponse? listed) =
            await new DeliveryLookup(api, AccessDenied.ChangeWebhooks).ResolveAsync(reference, cancellationToken);
        IReadOnlyList<WebhookResponse> webhooks =
            await new WebhookLookup(api, AccessDenied.ChangeWebhooks).ListAsync(cancellationToken);

        string shortId = ShortId.Of(id);
        WebhookResponse? webhook = null;
        if (listed is not null)
        {
            Guid subscriptionId = listed.SubscriptionId;
            webhook = webhooks.FirstOrDefault(candidate => candidate.Id == subscriptionId);
            if (Is(listed, DeliveryState.Delivered))
            {
                WriteNothingSent(context);
                context.Output.Info("Delivery " + shortId + " was already delivered, so there is nothing to send again.");
                return ExitCodes.Success;
            }

            if (Is(listed, DeliveryState.Pending) && !DeliveryState.IsRetrying(listed))
            {
                WriteNothingSent(context);
                context.Output.Info("Delivery " + shortId + " has not failed; it waits for its next attempt.");
                return ExitCodes.Success;
            }

            if (webhook is not { IsActive: true })
            {
                string named = webhook is null ? "webhook " + ShortId.Of(listed.SubscriptionId) : "webhook " + WebhookText.Label(webhook);
                throw new CliException(
                    "Delivery " + shortId + " belongs to " + named + ", which was removed, so it cannot be sent again.",
                    ExitCodes.InvalidData,
                    "Replays reach only active webhooks; add the address again with `kyberware webhooks add <url> --event <event>` for new events.");
            }
        }

        WebhookDeliveryReplayResponse response;
        try
        {
            response = await api.SendAsync<WebhookDeliveryReplayResponse>(
                HttpMethod.Post,
                WebhookApi.Replay(id),
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeWebhooks(ex);
        }
        catch (KyberwareApiException ex) when (ex.IsNotFound)
        {
            throw new CliException(
                "There is no delivery with the id " + id.ToString("D", CultureInfo.InvariantCulture) + " in this workspace.",
                ExitCodes.NotFound,
                "`kyberware webhooks deliveries list` shows the newest deliveries.",
                ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 409
            && string.Equals(ex.Problem?.Type, ProblemCodes.WriteConflict, StringComparison.Ordinal))
        {
            // The server's detail speaks of subscriptions; the CLI says what it means.
            throw new CliException(
                "Delivery " + shortId + " cannot be sent again: it was delivered meanwhile, or its webhook was removed.",
                ExitCodes.InvalidData,
                "`kyberware webhooks deliveries list --all` shows its state.",
                ex);
        }

        if (context.IsMachineFormat)
        {
            context.Output.WriteDetails(response, DeliveryColumns.ReplayRow(response));
        }

        if (listed is not null && webhook is not null)
        {
            context.Output.Success(
                "Delivery " + shortId + " queued again: " + TerminalText.Reveal(listed.EventType ?? string.Empty) + " to "
                    + WebhookText.Address(webhook) + ".");
            context.Output.Info(
                "Check how it went with `kyberware webhooks deliveries list --webhook " + ShortId.Of(webhook.Id) + "`.");
        }
        else
        {
            context.Output.Success("Delivery " + shortId + " queued again.");
            context.Output.Info("Check how it went with `kyberware webhooks deliveries list`.");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Writes the document of a replay that needed no request in the JSON, YAML and CSV formats:
    /// <c>{"replayed_count":0,"delivery_ids":[]}</c>.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    private static void WriteNothingSent(CliContext context)
    {
        if (context.IsMachineFormat)
        {
            WebhookDeliveryReplayResponse none = new() { ReplayedCount = 0, DeliveryIds = [] };
            context.Output.WriteDetails(none, DeliveryColumns.ReplayRow(none));
        }
    }

    /// <summary>Whether a delivery has a status, compared trimmed and ignoring case as <see cref="DeliveryState"/> does.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="status">The status, lower case.</param>
    /// <returns><see langword="true"/> when it has the status.</returns>
    private static bool Is(WebhookDeliveryResponse delivery, string status) =>
        string.Equals((delivery.Status ?? string.Empty).Trim(), status, StringComparison.OrdinalIgnoreCase);
}
