using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// How the webhook commands name a webhook, its state and its events in sentences, and how they repeat
/// what the user typed.
/// </summary>
/// <remarks>
/// Sentences never print a full URL, only <see cref="WebhookDisplay.ShortUrl"/>, so a token in a query
/// string never reaches a status line or a log.
/// </remarks>
internal static class WebhookText
{
    /// <summary>The state of a webhook that receives events.</summary>
    public const string ActiveWord = "active";

    /// <summary>
    /// The state of a webhook the server lists as inactive: nothing can switch it on again, so the CLI calls
    /// it removed.
    /// </summary>
    public const string RemovedWord = "removed";

    /// <summary>A webhook in a sentence: its short id and its address, <c>1c4b7a90 (hooks.example.com/kyberware)</c>.</summary>
    /// <param name="webhook">The webhook.</param>
    /// <returns>The label.</returns>
    public static string Label(WebhookResponse webhook)
    {
        ArgumentNullException.ThrowIfNull(webhook);
        return ShortId.Of(webhook.Id) + " (" + Address(webhook) + ")";
    }

    /// <summary>The address of a webhook without scheme, query and fragment (<see cref="WebhookDisplay.ShortUrl"/>).</summary>
    /// <param name="webhook">The webhook.</param>
    /// <returns>The address, for example <c>hooks.example.com/kyberware</c>.</returns>
    public static string Address(WebhookResponse webhook)
    {
        ArgumentNullException.ThrowIfNull(webhook);
        return WebhookDisplay.ShortUrl(webhook.Url ?? string.Empty);
    }

    /// <summary>The state of a webhook: <see cref="ActiveWord"/> or <see cref="RemovedWord"/>.</summary>
    /// <param name="webhook">The webhook.</param>
    /// <returns>The word.</returns>
    public static string State(WebhookResponse webhook)
    {
        ArgumentNullException.ThrowIfNull(webhook);
        return webhook.IsActive ? ActiveWord : RemovedWord;
    }

    /// <summary>
    /// Event names in a sentence: joined with <c>, </c> and with <c> and </c> before the last, for example
    /// <c>attribution.created and link.quarantined</c>; each made visible with
    /// <see cref="TerminalText.Reveal(string)"/>.
    /// </summary>
    /// <param name="events">The event names.</param>
    /// <returns>The words; empty for no events.</returns>
    public static string EventSentence(IReadOnlyList<string> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return JoinWords([.. events.Select(name => TerminalText.Reveal(name ?? string.Empty))], " and ");
    }

    /// <summary>
    /// What the user typed, safe to repeat in a message: every key or token in it redacted, every invisible
    /// character made visible.
    /// </summary>
    /// <param name="text">The text as typed.</param>
    /// <returns>The text to show.</returns>
    public static string Echo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TerminalText.Reveal(ApiKeyShape.RedactKeys(text));
    }

    /// <summary>Joins words with <c>, </c>, and with a conjunction before the last: <c>a, b and c</c>.</summary>
    /// <param name="words">The words.</param>
    /// <param name="last">The separator before the last word, for example <c> and </c> or <c> or </c>.</param>
    /// <returns>The joined words; empty for none.</returns>
    internal static string JoinWords(IReadOnlyList<string> words, string last)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(last);

        return words.Count switch
        {
            0 => string.Empty,
            1 => words[0],
            _ => string.Join(", ", words.Take(words.Count - 1)) + last + words[^1],
        };
    }
}
