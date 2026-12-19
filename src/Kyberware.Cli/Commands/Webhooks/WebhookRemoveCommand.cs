using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// <c>kyberware webhooks remove &lt;webhook&gt;</c>: switches a webhook off for good
/// (<c>DELETE /api/v1/webhooks/{id}</c>). Its delivery history stays, and nothing can switch it on again, so in a
/// terminal the user types its host to confirm; <c>--yes</c> skips the question, and without a terminal
/// <c>--yes</c> is required. A webhook that is removed already needs no request.
/// </summary>
internal static class WebhookRemoveCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description =
        "Switch a webhook off for good. Its delivery history stays. Asks you to type its host unless --yes is given.";

    /// <summary>What removing a webhook means, in the question.</summary>
    private const string Consequences = " gets no more events; its delivery history stays; this cannot be undone)";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> webhook = WebhookArgument.Create();
        Command remove = new("remove", Description);
        remove.Arguments.Add(webhook);
        remove.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, parse.GetValue(webhook), token),
                cancellationToken);
        });
        return remove;
    }

    /// <summary>Removes the webhook after the confirmation.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="text">The <c>&lt;webhook&gt;</c> argument as typed.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string? text, CancellationToken cancellationToken)
    {
        WebhookReference reference = WebhookReference.Parse(text);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        WebhookResponse webhook = await new WebhookLookup(api, AccessDenied.ChangeWebhooks).ResolveAsync(reference, cancellationToken);

        string shortId = ShortId.Of(webhook.Id);
        string address = WebhookText.Address(webhook);
        if (!webhook.IsActive)
        {
            WriteResult(context, webhook, removed: true);
            context.Output.Info("Webhook " + WebhookText.Label(webhook) + " is already removed.");
            return ExitCodes.Success;
        }

        string host = WebhookDisplay.Host(webhook.Url ?? string.Empty);
        bool typeable = Confirmation.IsTypeable(host);
        string what = typeable
            ? "remove webhook " + shortId + " (" + address + Consequences
            : "remove webhook " + shortId + ", whose host cannot be typed (" + address + Consequences;
        bool confirmed = await Confirmation.ConfirmByTypingAsync(
            context,
            what,
            typeable ? host : shortId,
            "Removing webhook " + shortId,
            "remove",
            cancellationToken);
        if (!confirmed)
        {
            WriteResult(context, webhook, removed: false);
            context.Output.Info("Webhook " + shortId + " was kept.");
            return ExitCodes.Success;
        }

        try
        {
            await api.SendAsync(HttpMethod.Delete, WebhookApi.Webhook(webhook.Id), IdempotencyKeys.New(), cancellationToken, WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeWebhooks(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw new CliException("Webhook " + shortId + " is no longer there.", ExitCodes.NotFound, WebhookLookup.ListHint, ex);
        }

        WriteResult(context, webhook, removed: true);
        context.Output.Success("Webhook " + shortId + " removed: " + address + " gets no more events.");
        context.Output.Info("Its delivery history stays, and deliveries still waiting for it are given up.");
        return ExitCodes.Success;
    }

    /// <summary>Writes the <see cref="WebhookRemoveResult"/> in the JSON, YAML and CSV formats.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="webhook">The webhook.</param>
    /// <param name="removed">Whether it is removed now.</param>
    private static void WriteResult(CliContext context, WebhookResponse webhook, bool removed)
    {
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new WebhookRemoveResult(webhook.Id, webhook.Url, removed));
        }
    }
}
