using System.CommandLine;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// The <c>&lt;webhook&gt;</c> argument of <c>webhooks remove</c> and <c>webhooks test</c>, and the
/// <c>--webhook</c> option of <c>webhooks deliveries list</c> and <c>replay-dead</c>. Both are read with
/// <see cref="WebhookReference.Parse"/> and found with <see cref="WebhookLookup"/>.
/// </summary>
internal static class WebhookArgument
{
    /// <summary>What names a webhook.</summary>
    private const string Names = ": its id, the last 8 characters of its id, its URL, or the host of its URL.";

    /// <summary>Creates the <c>&lt;webhook&gt;</c> argument.</summary>
    /// <returns>The argument; exactly one value.</returns>
    public static Argument<string> Create() =>
        new("webhook")
        {
            Description = "The webhook" + Names,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>Creates the <c>--webhook &lt;webhook&gt;</c> option.</summary>
    /// <param name="description">What the option does in its command, up to the words "this webhook".</param>
    /// <returns>The option; exactly one value when given.</returns>
    public static Option<string?> CreateOption(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        return new Option<string?>("--webhook")
        {
            Description = description + Names,
            HelpName = "webhook",
            Arity = ArgumentArity.ExactlyOne,
        };
    }
}
