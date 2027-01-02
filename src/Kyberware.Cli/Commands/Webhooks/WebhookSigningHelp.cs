using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// The three lines <c>webhooks add</c> shows once to explain how a delivery is signed and checked: the headers,
/// the <c>v1</c> HMAC with the signing secret, and the <c>v2</c> Ed25519 signature with the id of the webhook and the
/// key of the server's JWKS document.
/// </summary>
internal static class WebhookSigningHelp
{
    /// <summary>The headers of every delivery.</summary>
    public const string HeadersLine =
        "Each delivery is a POST with the headers Kyberware-Event (the event) and Kyberware-Signature: t=<unix time>,"
        + " v1=<HMAC-SHA256>, v2=<Ed25519>, kid=<key id>. Ignore a part that you do not know: a later release can add one.";

    /// <summary>How to check the <c>v1</c> signature.</summary>
    public const string SymmetricLine =
        "To check v1, decode the signing secret from base64 and compute HMAC-SHA256 over t, a dot and the raw body;"
        + " compare in constant time and refuse a t more than 5 minutes old.";

    /// <summary>The three lines, in order.</summary>
    /// <param name="webhookId">The id of the new webhook, which <c>v2</c> signs.</param>
    /// <param name="server">The server the profile signed in to, whose JWKS document holds the signing keys.</param>
    /// <param name="signingKeyId">The id of the key that signs now, or <see langword="null"/> when the server named none.</param>
    /// <returns>The lines.</returns>
    public static IReadOnlyList<string> Lines(Guid webhookId, Uri server, string? signingKeyId)
    {
        ArgumentNullException.ThrowIfNull(server);

        string keys = "To check v2 without the secret, verify it over t, a dot, the webhook id " + webhookId
            + ", a dot and the raw body, with the key kid from " + ServerAddress.Format(server)
            + "/.well-known/jwks.json. Store the id now, and never take it from a request.";
        if (!string.IsNullOrWhiteSpace(signingKeyId))
        {
            keys += " The current key is " + TerminalText.Reveal(signingKeyId) + ".";
        }

        return [HeadersLine, SymmetricLine, keys];
    }
}
