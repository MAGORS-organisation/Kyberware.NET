using System.Globalization;
using System.Text.RegularExpressions;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// The words of a delivery in tables and messages: why it failed, how it went, and which webhook it belongs to.
/// </summary>
/// <remarks>
/// The server's own error texts that speak of a "subscription" or of its address rules are named in CLI words
/// (<see cref="Reason"/>); the two refusals of the server's connect-time guard reach the API with
/// <c> (&lt;host&gt;:&lt;port&gt;)</c> appended by .NET's HTTP handler, so they match with or without it. A
/// reworded server text falls back to the error as sent, made visible. JSON and CSV keep the texts raw.
/// </remarks>
internal static partial class DeliveryText
{
    /// <summary>The longest reason a table shows; a longer error is cut to 59 characters and <c>…</c>.</summary>
    public const int MaxReasonLength = 60;

    /// <summary>The connect-time guard's refusal of an internal host name.</summary>
    private const string InternalHost = "The destination host is an internal name and is never a permitted target.";

    /// <summary>
    /// The connect-time guard's refusal of a host with no permitted address. The server says the same about a host that does
    /// not resolve.
    /// </summary>
    private const string NoPublicAddress = "The host does not resolve, or not all of its addresses are public.";

    /// <summary>The cell of an absent value.</summary>
    private const string None = "-";

    /// <summary>Separates the parts of a result cell.</summary>
    private const string Separator = " · ";

    /// <summary>The server texts that are shown in CLI words, compared ordinal; the guard texts also with their suffix.</summary>
    private static readonly (string Server, string Words, bool Guard)[] KnownErrors =
    [
        ("The subscription is no longer active.", "webhook removed", false),
        ("The subscription this delivery belongs to no longer exists.", "webhook no longer exists", false),
        ("The subscription secret could not be decrypted; the delivery was not sent.", "the server cannot read the webhook's secret", false),
        ("The destination URL is not a permitted target.", "the server's rules no longer allow this address", false),
        (InternalHost, "the host is an internal name, which the server refuses", true),
        (NoPublicAddress, "the host does not resolve, or it has no public address", true),

        // The text of 1.0.0-a3, in a delivery that is stored since then.
        ("The destination resolves only to addresses that are not permitted targets.", "the host has no public address, so the server refuses it", true),
    ];

    /// <summary>
    /// Why a delivery or a test failed: <c>HTTP &lt;code&gt;</c> when the endpoint answered; else the error in CLI
    /// words when it is one of the server texts the CLI knows; else the error as sent, made visible, and with
    /// <paramref name="shorten"/> cut to <see cref="MaxReasonLength"/> characters (CLI words are never cut).
    /// </summary>
    /// <param name="responseCode">The HTTP status the endpoint answered with, or <see langword="null"/>.</param>
    /// <param name="error">The server's error text, or <see langword="null"/>.</param>
    /// <param name="shorten">Whether a long error is cut, for a table cell.</param>
    /// <returns>The reason, or <see langword="null"/> when there is neither a code nor an error.</returns>
    public static string? Reason(int? responseCode, string? error, bool shorten)
    {
        if (responseCode is int code)
        {
            return "HTTP " + code.ToString(CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(error))
        {
            return null;
        }

        foreach ((string server, string words, bool guard) in KnownErrors)
        {
            if (Matches(error, server, guard))
            {
                return words;
            }
        }

        string shown = TerminalText.Reveal(error.Trim());
        if (!shorten || shown.Length <= MaxReasonLength)
        {
            return shown;
        }

        int cut = MaxReasonLength - 1;
        if (char.IsHighSurrogate(shown[cut - 1]))
        {
            cut--;
        }

        return shown[..cut] + "…";
    }

    /// <summary>
    /// Whether an error is a refusal of the server's connect-time guard: the host is an internal name, does not
    /// resolve, or has no permitted address. The endpoint was then never contacted, and only a public address helps.
    /// </summary>
    /// <param name="error">The server's error text, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> for one of the two guard texts, with or without the host and port after it.</returns>
    public static bool IsRefusedHost(string? error) =>
        error is not null && (Matches(error, InternalHost, guard: true) || Matches(error, NoPublicAddress, guard: true));

    /// <summary>
    /// The <c>Result</c> cell of <c>webhooks deliveries list</c>: for a delivered one the reason or <c>-</c>; for one
    /// that is retrying <c>&lt;reason&gt; · try &lt;n&gt; at &lt;time&gt;</c> (or <c>soon</c> without a time); for a
    /// waiting one <c>-</c>; for one given up <c>[&lt;reason&gt; · ]&lt;n&gt; attempts</c>; else the reason or
    /// <c>-</c>.
    /// </summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="zone">The time zone the next attempt is shown in.</param>
    /// <returns>The cell text.</returns>
    public static string Result(WebhookDeliveryResponse delivery, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(zone);

        string? reason = Reason(delivery.ResponseCode, delivery.LastError, shorten: true);
        if (DeliveryState.IsRetrying(delivery))
        {
            string next = "try " + (delivery.Attempt + 1).ToString(CultureInfo.InvariantCulture)
                + (delivery.NextAttemptAt is DateTimeOffset at ? " at " + DisplayFormat.Timestamp(at, zone) : " soon");
            return reason is null ? next : reason + Separator + next;
        }

        if (DeliveryState.IsGivenUp(delivery))
        {
            string attempts = delivery.Attempt == 1 ? "1 attempt" : DisplayFormat.Count(delivery.Attempt) + " attempts";
            return reason is null ? attempts : reason + Separator + attempts;
        }

        if (IsPending(delivery))
        {
            // Waiting for its first attempt, or being sent: nothing has failed yet.
            return None;
        }

        return reason ?? None;
    }

    /// <summary>
    /// The <c>Webhook</c> cell of a delivery: the address of its webhook, with <c> (removed)</c> for a removed one;
    /// <c>webhook &lt;short id&gt;</c> for a webhook the list does not hold.
    /// </summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="webhooks">The webhooks of the workspace by id.</param>
    /// <returns>The cell text.</returns>
    public static string WebhookCell(WebhookDeliveryResponse delivery, IReadOnlyDictionary<Guid, WebhookResponse> webhooks)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(webhooks);

        if (!webhooks.TryGetValue(delivery.SubscriptionId, out WebhookResponse? webhook))
        {
            return "webhook " + ShortId.Of(delivery.SubscriptionId);
        }

        string address = WebhookText.Address(webhook);
        return webhook.IsActive ? address : address + " (" + WebhookText.RemovedWord + ")";
    }

    /// <summary>Whether a delivery's status is <c>pending</c>, compared trimmed and ignoring case.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <returns><see langword="true"/> when it waits for an attempt.</returns>
    private static bool IsPending(WebhookDeliveryResponse delivery) =>
        string.Equals((delivery.Status ?? string.Empty).Trim(), DeliveryState.Pending, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an error is a server text, for a guard text also followed by <c> (&lt;host&gt;:&lt;port&gt;)</c>.</summary>
    /// <param name="error">The error as sent.</param>
    /// <param name="server">The server text.</param>
    /// <param name="guard">Whether the text comes from the connect-time guard, which .NET suffixes.</param>
    /// <returns><see langword="true"/> when the error is the text.</returns>
    private static bool Matches(string error, string server, bool guard)
    {
        if (string.Equals(error, server, StringComparison.Ordinal))
        {
            return true;
        }

        return guard
            && error.StartsWith(server, StringComparison.Ordinal)
            && HostAndPortSuffix().IsMatch(error.AsSpan(server.Length));
    }

    /// <summary>The suffix .NET's HTTP handler appends to a failure of its connect callback: <c> (hooks.example.com:443)</c>.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^ \([^()\s]+:[0-9]{1,5}\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostAndPortSuffix();
}
