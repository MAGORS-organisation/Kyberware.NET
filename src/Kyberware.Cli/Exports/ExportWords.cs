using Kyberware.Cli.Output;

namespace Kyberware.Cli.Exports;

/// <summary>
/// The words of the export summary: a label for each file of the archive, and the phrases of the
/// <c>Not in the archive:</c> line, from the manifest's omissions and from what the export layout leaves out
/// without a word.
/// </summary>
/// <remarks>
/// The manifest's omission sentences are server words (tenants, engine keys, endpoints); they are never
/// printed. Each is named by its identifier, the text before its first <c>:</c>, mapped to a CLI phrase.
/// </remarks>
internal static class ExportWords
{
    /// <summary>The identifier of the omission of the raw clicks, which the summary names in a line of its own.</summary>
    public const string RawClicks = "click_events";

    /// <summary>The label of each file the server writes, in archive order.</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["tenant.ndjson"] = "Workspace",
        ["domains.ndjson"] = "Domains",
        ["apps.ndjson"] = "Apps",
        ["campaigns.ndjson"] = "Templates",
        ["links.ndjson"] = "Links",
        ["webhooks.ndjson"] = "Webhooks",
        ["api_keys.ndjson"] = "API keys",
        ["installs.ndjson"] = "Installs",
        ["attributions.ndjson"] = "Attributions",
        ["abuse_reports.ndjson"] = "Abuse reports",
        ["audit_log.ndjson"] = "Audit log",
    };

    /// <summary>The phrase of each omission identifier the CLI knows; the raw clicks have none (their own line).</summary>
    private static readonly Dictionary<string, string?> Phrases = new(StringComparer.Ordinal)
    {
        ["api_keys.hash"] = "API key hashes",
        ["sdk_keys"] = "SDK keys",
        ["webhook_subscriptions.secret_encrypted"] = "webhook signing secrets",
        ["installs.login_key_hash"] = "the account hashes of app users",
        ["audit_log.actor_id"] = "the instance operator's ids in the audit log",
        ["click_login_hints"] = "login hints",
        ["claim_codes"] = "claim codes",
        ["signing_keys"] = "signing keys",
        [RawClicks] = null,
        ["links.quarantined_at"] = QuarantinedLinks,
        ["api_keys.revoked_at"] = RevokedApiKeys,
        ["sdk_events"] = SdkEvents,
        ["webhook_deliveries"] = WebhookDeliveries,
        ["link_versions"] = LinkVersions,
        ["domain_verifications"] = DomainChecks,
    };

    /// <summary>
    /// What the export layout that this CLI knows leaves out, also when the manifest does not name it, in the order the line
    /// names it.
    /// </summary>
    private static readonly string[] UnnamedGaps =
    [
        QuarantinedLinks,
        RevokedApiKeys,
        SdkEvents,
        WebhookDeliveries,
        LinkVersions,
        DomainChecks,
    ];

    /// <summary>The phrase of the links in quarantine.</summary>
    private const string QuarantinedLinks = "quarantined links";

    /// <summary>The phrase of the revoked API keys.</summary>
    private const string RevokedApiKeys = "revoked API keys";

    /// <summary>The phrase of the SDK events.</summary>
    private const string SdkEvents = "SDK events (conversions and other app events)";

    /// <summary>The phrase of the webhook deliveries.</summary>
    private const string WebhookDeliveries = "webhook delivery history";

    /// <summary>The phrase of the link versions.</summary>
    private const string LinkVersions = "link version history";

    /// <summary>The phrase of the results of the domain checks.</summary>
    private const string DomainChecks = "domain check history";

    /// <summary>The label of a file of the archive in the <c>Rows in the archive</c> section.</summary>
    /// <param name="entry">The name of the entry, for example <c>campaigns.ndjson</c>.</param>
    /// <returns>For example <c>Templates</c>; the name itself, with nothing invisible left, for a file the CLI does not know.</returns>
    public static string Label(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Labels.TryGetValue(entry, out string? label) ? label : TerminalText.Reveal(entry);
    }

    /// <summary>
    /// The identifier of an omission sentence: the text before its first <c>:</c>, trimmed, or the whole
    /// sentence when it has none; with nothing invisible left.
    /// </summary>
    /// <param name="omission">The sentence, for example <c>sdk_keys: omitted entirely, …</c>.</param>
    /// <returns>The identifier, for example <c>sdk_keys</c>, or <see langword="null"/> for a blank sentence.</returns>
    public static string? OmissionIdentifier(string omission)
    {
        ArgumentNullException.ThrowIfNull(omission);

        int colon = omission.IndexOf(':', StringComparison.Ordinal);
        string identifier = (colon < 0 ? omission : omission[..colon]).Trim();
        return identifier.Length == 0 ? null : TerminalText.Reveal(identifier);
    }

    /// <summary>
    /// The phrases of the <c>Not in the archive:</c> line: the manifest's omissions, each by its CLI phrase (an
    /// identifier the CLI does not know as it is; the raw clicks not at all, they have a line of their own); then,
    /// for the layout this CLI knows, what it leaves out without a word, each only when the manifest did not name it.
    /// Every phrase once, in that order.
    /// </summary>
    /// <param name="manifestOmissions">The omission sentences of the manifest.</param>
    /// <param name="schemaVersion">The export layout of the archive, for example <c>2.0</c>.</param>
    /// <returns>The phrases; empty when there is nothing to name.</returns>
    public static IReadOnlyList<string> Omissions(IReadOnlyList<string> manifestOmissions, string? schemaVersion)
    {
        ArgumentNullException.ThrowIfNull(manifestOmissions);

        List<string> phrases = [];
        foreach (string omission in manifestOmissions)
        {
            if (omission is null || OmissionIdentifier(omission) is not { } identifier)
            {
                continue;
            }

            string? phrase = Phrases.TryGetValue(identifier, out string? known) ? known : identifier;
            if (phrase is not null && !phrases.Contains(phrase, StringComparer.Ordinal))
            {
                phrases.Add(phrase);
            }
        }

        if (string.Equals(schemaVersion, ExportArchiveCheck.KnownSchemaVersion, StringComparison.Ordinal))
        {
            foreach (string gap in UnnamedGaps)
            {
                if (!phrases.Contains(gap, StringComparer.Ordinal))
                {
                    phrases.Add(gap);
                }
            }
        }

        return phrases;
    }

    /// <summary>Whether the manifest says the raw clicks are not in the archive (<c>click_events</c>).</summary>
    /// <param name="manifestOmissions">The omission sentences of the manifest.</param>
    /// <returns><see langword="true"/> when one of them is about the raw clicks.</returns>
    public static bool OmitsRawClicks(IReadOnlyList<string> manifestOmissions)
    {
        ArgumentNullException.ThrowIfNull(manifestOmissions);

        return manifestOmissions.Any(
            omission => omission is not null && string.Equals(OmissionIdentifier(omission), RawClicks, StringComparison.Ordinal));
    }

    /// <summary>Joins phrases as a sentence does: <c>a</c>, <c>a and b</c>, <c>a, b and c</c>.</summary>
    /// <param name="phrases">The phrases; at least one.</param>
    /// <returns>The joined text.</returns>
    public static string Join(IReadOnlyList<string> phrases)
    {
        ArgumentNullException.ThrowIfNull(phrases);

        return phrases.Count switch
        {
            0 => string.Empty,
            1 => phrases[0],
            _ => string.Join(", ", phrases.Take(phrases.Count - 1)) + " and " + phrases[^1],
        };
    }
}
