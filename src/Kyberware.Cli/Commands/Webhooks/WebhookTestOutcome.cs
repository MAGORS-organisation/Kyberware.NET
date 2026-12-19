using System.Globalization;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// What the answer of <c>webhooks test</c> means: <c>delivered</c> succeeds (exit code 0); <c>failed</c> is a
/// refusal or an unreachable endpoint (exit code 5) with a hint by the status the endpoint answered;
/// <c>unsendable</c> means the server sent nothing (exit code 1); any other outcome is one this version of the
/// CLI does not know (exit code 1).
/// </summary>
/// <remarks>
/// The server's <c>error</c> restates the status for an HTTP answer, so it is shown only when there is no status.
/// </remarks>
internal static class WebhookTestOutcome
{
    /// <summary>The outcome of a test the endpoint accepted.</summary>
    public const string Delivered = "delivered";

    /// <summary>The outcome of a test the endpoint refused or that did not reach it.</summary>
    public const string Failed = "failed";

    /// <summary>The outcome of a test the server could not send at all.</summary>
    public const string Unsendable = "unsendable";

    /// <summary>The failure an answer stands for.</summary>
    /// <param name="result">The answer of the test.</param>
    /// <param name="webhook">The tested webhook.</param>
    /// <returns><see langword="null"/> when the endpoint accepted the event; else the failure to report.</returns>
    public static CliException? Failure(TestWebhookResponse result, WebhookResponse webhook)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(webhook);

        string address = WebhookText.Address(webhook);
        string shortId = ShortId.Of(webhook.Id);
        string outcome = (result.Outcome ?? string.Empty).Trim();
        if (Is(outcome, Delivered))
        {
            return null;
        }

        if (Is(outcome, Failed) && result.ResponseCode is int code)
        {
            string message = "The test event was not accepted: " + address + " answered HTTP " + code.ToString(CultureInfo.InvariantCulture)
                + " after " + DisplayFormat.Count(result.ElapsedMs) + " ms.";
            if (IsGivenUpAtOnce(code))
            {
                message += " Real deliveries that get this answer are given up at once.";
            }

            return new CliException(message, ExitCodes.InvalidData, Hint(code, webhook));
        }

        if (Is(outcome, Failed))
        {
            string host = WebhookDisplay.Host(webhook.Url ?? string.Empty);
            string hint = DeliveryText.IsRefusedHost(result.Error)
                ? "Point " + host + " at a public address, or add a webhook with a public HTTPS address"
                    + " (`kyberware webhooks add <url> --event <event>`) and remove this one."
                : "Check that " + host + " is reachable from the Kyberware server over HTTPS, then run `kyberware webhooks test "
                    + shortId + "` again.";
            return new CliException("The test event did not reach " + address + ": " + ReasonSentence(result.Error), ExitCodes.InvalidData, hint);
        }

        if (Is(outcome, Unsendable))
        {
            return new CliException(
                "The server could not send the test event: " + ReasonSentence(result.Error),
                ExitCodes.ServerError,
                "Nothing was sent. The webhook settings of the server or the address of this webhook need a change;"
                    + " ask the operator of the Kyberware server.");
        }

        return new CliException(
            "The server reported the test as \"" + TerminalText.Reveal(outcome) + "\", which this version of the Kyberware CLI does not know.",
            ExitCodes.ServerError,
            KyberwareApiClient.VersionHint);
    }

    /// <summary>The hint for an endpoint that answered a test with a status other than 2xx.</summary>
    /// <param name="responseCode">The status the endpoint answered with.</param>
    /// <param name="webhook">The tested webhook.</param>
    /// <returns>The hint.</returns>
    public static string Hint(int responseCode, WebhookResponse webhook)
    {
        ArgumentNullException.ThrowIfNull(webhook);

        string again = "`kyberware webhooks test " + ShortId.Of(webhook.Id) + "` again.";
        return responseCode switch
        {
            >= 300 and <= 399 => "The endpoint redirects, and Kyberware does not follow redirects. Add the final address with"
                + " `kyberware webhooks add <url> --event <event>`, then remove this webhook.",
            401 or 403 => "Check that the endpoint verifies the signature with this webhook's signing secret. If the secret is lost,"
                + " add a new webhook with `kyberware webhooks add` and remove this one.",
            404 or 405 or 410 => "Check the path of the address: the endpoint must accept POST requests there.",
            408 or 429 or (>= 500 and <= 599) => "The endpoint failed or was busy; check its logs, then run " + again,
            _ => "The endpoint refused the event; check its logs for the reason, then run " + again,
        };
    }

    /// <summary>
    /// Whether a real delivery that gets an answer is given up at once instead of retried: a redirect, which is
    /// never followed, and every 4xx but 408 and 429.
    /// </summary>
    /// <param name="code">The status the endpoint answered with.</param>
    /// <returns><see langword="true"/> when the server gives such a delivery up at once.</returns>
    private static bool IsGivenUpAtOnce(int code) =>
        code is (>= 300 and <= 399) or (>= 400 and <= 499 and not 408 and not 429);

    /// <summary>
    /// The reason of a test that reached no endpoint, as the end of a sentence: the error in CLI words or as sent,
    /// with a final period; <c>no answer.</c> when the server gave none.
    /// </summary>
    /// <param name="error">The server's error text, or <see langword="null"/>.</param>
    /// <returns>The reason.</returns>
    private static string ReasonSentence(string? error)
    {
        string? reason = DeliveryText.Reason(null, error, shorten: false);
        if (reason is null)
        {
            return "no answer.";
        }

        return reason.EndsWith('.') ? reason : reason + ".";
    }

    /// <summary>Whether an outcome is a known one, ignoring case.</summary>
    /// <param name="outcome">The outcome as sent, trimmed.</param>
    /// <param name="known">The known outcome.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    private static bool Is(string outcome, string known) => string.Equals(outcome, known, StringComparison.OrdinalIgnoreCase);
}
