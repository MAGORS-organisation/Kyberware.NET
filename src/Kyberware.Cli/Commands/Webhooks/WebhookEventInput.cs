using Kyberware.Cli.Links;
using Kyberware.Cli.Webhooks;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// Reads the <c>--event</c> values of <c>webhooks add</c> before the profile is read: every value may hold a
/// comma list; each name is accepted ignoring case and sent in the server's spelling, which it compares ordinal.
/// </summary>
internal static class WebhookEventInput
{
    /// <summary>The help text of <c>--event</c>.</summary>
    public const string OptionDescription =
        "An event to send: attribution.created, link.created, link.updated, link.quarantined, link.released,"
        + " domain.verification_failed or webhook.test. Repeat the option or separate events with commas. Required.";

    /// <summary>The event that only <c>kyberware webhooks test</c> sends, to any webhook.</summary>
    public const string TestEvent = "webhook.test";

    /// <summary>Reads the events.</summary>
    /// <param name="values">The values of <c>--event</c>, or <see langword="null"/> when it was not given.</param>
    /// <returns>The events in their canonical spelling, in the order given, without duplicates.</returns>
    /// <exception cref="CliException">
    /// No event was given, or an entry is no event name (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static IReadOnlyList<string> Parse(IEnumerable<string>? values)
    {
        IReadOnlyList<string> entries = LinkOptionParsers.SplitList(values);
        if (entries.Count == 0)
        {
            throw new CliException(
                "Choose the events with --event, for example --event attribution.created.",
                ExitCodes.Usage,
                "Events: " + string.Join(", ", WebhookEvents.All) + ". Repeat --event or separate events with commas.");
        }

        List<string> events = [];
        foreach (string entry in entries)
        {
            string? name = WebhookEvents.All.FirstOrDefault(known => string.Equals(known, entry, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                throw new CliException(
                    "\"" + WebhookText.Echo(entry) + "\" is not a webhook event. Use one of: " + string.Join(", ", WebhookEvents.All) + ".",
                    ExitCodes.Usage);
            }

            if (!events.Contains(name, StringComparer.Ordinal))
            {
                events.Add(name);
            }
        }

        return events;
    }
}
