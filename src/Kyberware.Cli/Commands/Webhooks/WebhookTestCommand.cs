using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// <c>kyberware webhooks test &lt;webhook&gt;</c>: sends one signed <c>webhook.test</c> event to a webhook now
/// (<c>POST /api/v1/webhooks/{id}/test</c>) and shows how its endpoint answered. The server answers after its
/// own attempt, also for a removed webhook; the test is not recorded as a delivery.
/// </summary>
/// <remarks>
/// Testing is the command's purpose, so its document comes first in the machine formats, and the exit code
/// follows the outcome (<see cref="WebhookTestOutcome"/>): 0 delivered, 5 refused or unreachable, 1 unsendable.
/// </remarks>
internal static class WebhookTestCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Send one signed test event to a webhook now and show how its endpoint answered.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> webhook = WebhookArgument.Create();
        Command test = new("test", Description);
        test.Arguments.Add(webhook);
        test.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, parse.GetValue(webhook), token),
                cancellationToken);
        });
        return test;
    }

    /// <summary>Sends the test event and reports the outcome.</summary>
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
        if (!webhook.IsActive)
        {
            context.Output.Info("Webhook " + WebhookText.Label(webhook) + " is removed, so it gets no events; the test event is sent anyway.");
        }

        TestWebhookResponse result;
        try
        {
            result = await api.SendAsync<TestWebhookResponse>(
                HttpMethod.Post,
                WebhookApi.Test(webhook.Id),
                IdempotencyKeys.New(),
                cancellationToken,
                WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeWebhooks(ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 404)
        {
            throw new CliException("Webhook " + shortId + " is no longer there.", ExitCodes.NotFound, WebhookLookup.ListHint, ex);
        }

        if (context.IsMachineFormat)
        {
            context.Output.WriteDetails(result, WebhookColumns.TestRow(webhook.Id, result));
        }

        if (WebhookTestOutcome.Failure(result, webhook) is { } failure)
        {
            throw failure;
        }

        string address = WebhookText.Address(webhook);
        string elapsed = DisplayFormat.Count(result.ElapsedMs) + " ms.";
        context.Output.Success(result.ResponseCode is int code
            ? "Test event delivered: " + address + " answered HTTP " + code.ToString(CultureInfo.InvariantCulture) + " in " + elapsed
            : "Test event delivered to " + address + " in " + elapsed);
        return ExitCodes.Success;
    }
}
