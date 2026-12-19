using System.Globalization;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The health checks of <c>kyberware status</c> (part 6 spec §1.21), in this order: the domains' last
/// checks, the API keys, the webhook deliveries and the new abuse reports, each a
/// <see cref="StatusItem"/> built from a <see cref="WorkspaceSnapshot"/>. In every check the first
/// matching case wins.
/// </summary>
/// <remarks>
/// An inactive domain gets only the switched-off case: the edge serves no association files for it, so
/// its checks fail by design and its statuses go stale. Webhook counts use only deliveries of the
/// listed active webhooks, whose deliveries can still be replayed.
/// </remarks>
internal static class HealthChecks
{
    /// <summary>The id of the domains check.</summary>
    public const string DomainsId = "domains";

    /// <summary>The id of the API keys check.</summary>
    public const string ApiKeysId = "api_keys";

    /// <summary>The id of the webhooks check.</summary>
    public const string WebhooksId = "webhooks";

    /// <summary>The id of the abuse reports check.</summary>
    public const string AbuseId = "abuse";

    /// <summary>The label of the domains check.</summary>
    public const string DomainsLabel = "Domains";

    /// <summary>The label of the API keys check.</summary>
    public const string ApiKeysLabel = "API keys";

    /// <summary>The label of the webhooks check.</summary>
    public const string WebhooksLabel = "Webhooks";

    /// <summary>The label of the abuse reports check.</summary>
    public const string AbuseLabel = "Abuse";

    /// <summary>What the API keys and webhooks checks say when the key may not list them.</summary>
    public const string KeysReadText = "this key may not see them (needs an admin or owner key with keys:read)";

    /// <summary>What the abuse check says when the key may not list the reports.</summary>
    public const string LinksReadText = "this key may not see them (needs a key with links:read)";

    /// <summary>The command that shows the webhook deliveries (part 7).</summary>
    public const string DeliveriesCommand = "kyberware webhooks deliveries list";

    /// <summary>The command that shows the abuse reports (part 7).</summary>
    public const string AbuseCommand = "kyberware abuse reports";

    /// <summary>The command that creates the next owner key.</summary>
    public const string OwnerKeyCommand = "kyberware keys create --name <name> --role owner --expires-in 90d";

    /// <summary>How far ahead the API keys check looks for expiring keys.</summary>
    public static readonly TimeSpan ExpiryWindow = TimeSpan.FromDays(14);

    /// <summary>What follows <see cref="OwnerKeyCommand"/> when the bootstrap key is still in place.</summary>
    private static readonly string[] BootstrapSteps = ["kyberware login", "kyberware keys revoke " + BootstrapKey.DefaultName];

    /// <summary>The check kinds of a domain's stored statuses, in the order they are named.</summary>
    private static readonly string[] AssociationKinds = [DomainState.TlsKind, DomainState.AasaKind, DomainState.AssetlinksKind];

    /// <summary>The four health checks, in order: domains, API keys, webhooks, abuse.</summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <param name="now">The current instant, for key expiry.</param>
    /// <param name="zone">The zone times are shown in.</param>
    /// <returns>The checks; empty when the snapshot was read without the health checks.</returns>
    public static IReadOnlyList<StatusItem> Build(WorkspaceSnapshot snapshot, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zone);

        if (snapshot is not { ApiKeys: { } apiKeys, Webhooks: { } webhooks, AbuseReports: { } abuseReports })
        {
            return [];
        }

        return
        [
            DomainsItem(snapshot.Domains),
            ApiKeysItem(apiKeys, now, zone),
            WebhooksItem(webhooks, snapshot.Deliveries),
            AbuseItem(abuseReports),
        ];
    }

    /// <summary>
    /// The domains check: <c>no domains yet</c> (none); an active domain whose HTTPS, Apple file or
    /// Android file check failed (failed); one with a tolerated warning (attention); an inactive domain
    /// that does not wait for its DNS record (attention); a domain waiting for its DNS record or never
    /// checked (todo); else every domain passed (ok). Each case names the first such domain by host.
    /// </summary>
    /// <param name="domains">The domains readout.</param>
    /// <returns>The check.</returns>
    public static StatusItem DomainsItem(Readout<IReadOnlyList<DomainResponse>> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);

        if (domains is not { State: ReadoutState.Read, Value: { } all })
        {
            return StatusItem.NotRead(DomainsId, DomainsLabel, domains, AuthCommands.NotVisible);
        }

        if (all.Count == 0)
        {
            return Item(DomainsId, DomainsLabel, StatusState.None, "no domains yet");
        }

        DomainResponse[] byHost = [.. all.OrderBy(domain => domain.Host, StringComparer.Ordinal)];
        DomainResponse[] active = [.. byHost.Where(domain => domain.IsActive)];

        DomainResponse[] failing = [.. active.Where(domain => KindsWith(domain, DomainState.Failed).Length > 0)];
        if (failing.Length > 0)
        {
            DomainResponse first = failing[0];
            string more = failing.Length switch
            {
                1 => string.Empty,
                2 => ", and 1 more domain",
                _ => string.Create(CultureInfo.InvariantCulture, $", and {failing.Length - 1} more domains"),
            };
            return Item(
                DomainsId,
                DomainsLabel,
                StatusState.Failed,
                first.Host + ": " + string.Join(" and ", KindsWith(first, DomainState.Failed)) + " failed at the last check" + more,
                "kyberware domains verify " + first.Host);
        }

        if (active.FirstOrDefault(domain => KindsWith(domain, DomainState.Warning).Length > 0) is { } warned)
        {
            string[] kinds = KindsWith(warned, DomainState.Warning);
            return Item(
                DomainsId,
                DomainsLabel,
                StatusState.Attention,
                warned.Host + ": " + string.Join(" and ", kinds) + (kinds.Length == 1 ? " has a warning" : " have warnings"),
                "kyberware domains verify " + warned.Host);
        }

        if (byHost.FirstOrDefault(domain => !domain.IsActive && DomainState.Ownership(domain) != OwnershipState.Pending) is { } off)
        {
            return Item(
                DomainsId,
                DomainsLabel,
                StatusState.Attention,
                off.Host + " is switched off",
                "kyberware domains edit " + off.Host + " --activate");
        }

        DomainResponse[] neverChecked =
        [
            .. byHost.Where(domain => DomainState.IsWaitingForDns(domain)
                || KindsWith(domain, DomainState.Pending).Length == AssociationKinds.Length),
        ];
        if (neverChecked.Length > 0)
        {
            DomainResponse first = neverChecked[0];
            string more = neverChecked.Length > 1
                ? string.Create(CultureInfo.InvariantCulture, $", and {neverChecked.Length - 1} more")
                : string.Empty;
            return Item(
                DomainsId,
                DomainsLabel,
                StatusState.Todo,
                first.Host + " not checked yet" + more,
                "kyberware domains verify " + first.Host);
        }

        string passed = all.Count == 1
            ? "1 domain passed its last check"
            : string.Create(CultureInfo.InvariantCulture, $"{all.Count} domains passed their last checks");
        return Item(DomainsId, DomainsLabel, StatusState.Ok, passed);
    }

    /// <summary>
    /// The API keys check: every owner key that can manage API keys expires within
    /// <see cref="ExpiryWindow"/> (failed); the bootstrap key is still in place (attention); active keys
    /// expire within the window (attention); else the number of active keys (ok).
    /// </summary>
    /// <param name="keys">The API keys readout (revoked keys are not listed).</param>
    /// <param name="now">The current instant.</param>
    /// <param name="zone">The zone the expiry is shown in.</param>
    /// <returns>The check.</returns>
    public static StatusItem ApiKeysItem(Readout<IReadOnlyList<ApiKeyResponse>> keys, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(zone);

        if (keys is not { State: ReadoutState.Read, Value: { } all })
        {
            return StatusItem.NotRead(ApiKeysId, ApiKeysLabel, keys, KeysReadText);
        }

        if (KeyState.OwnerKeysExpiry(all, now) is DateTimeOffset end && end <= now + ExpiryWindow)
        {
            return Item(
                ApiKeysId,
                ApiKeysLabel,
                StatusState.Failed,
                "every owner key that can manage API keys expires by " + DisplayFormat.Timestamp(end, zone)
                    + "; after that nobody can create or revoke API keys",
                OwnerKeyCommand);
        }

        if (all.Any(key => BootstrapKey.IsRisk(key, now)))
        {
            return new StatusItem
            {
                Id = ApiKeysId,
                Label = ApiKeysLabel,
                State = StatusState.Attention,
                Summary = BootstrapKey.DefaultName + " is an Owner key without expiry",
                Next = OwnerKeyCommand,
                Then = BootstrapSteps,
            };
        }

        string[] expiring =
        [
            .. all.Where(key => KeyState.ExpiresWithin(key, now, ExpiryWindow))
                .Select(key => TerminalText.Reveal(key.Name ?? string.Empty)),
        ];
        if (expiring.Length > 0)
        {
            string count = expiring.Length == 1
                ? "1 key expires"
                : string.Create(CultureInfo.InvariantCulture, $"{expiring.Length} keys expire");
            return Item(
                ApiKeysId,
                ApiKeysLabel,
                StatusState.Attention,
                count + " within 14 days: " + string.Join(", ", expiring),
                "kyberware keys list");
        }

        int active = all.Count(key => string.Equals(KeyState.Of(key, now), KeyState.Active, StringComparison.Ordinal));
        string summary = active == 1
            ? "1 active key"
            : string.Create(CultureInfo.InvariantCulture, $"{active} active keys");
        return Item(ApiKeysId, ApiKeysLabel, StatusState.Ok, summary);
    }

    /// <summary>
    /// The webhooks check: <c>none set up</c> (none, no active webhook); deliveries of the active webhooks
    /// that were given up (failed); deliveries that failed and wait for a retry (attention); else
    /// <c>no failed deliveries</c> (ok).
    /// </summary>
    /// <param name="webhooks">The webhooks readout.</param>
    /// <param name="deliveries">
    /// The deliveries readout, <see langword="null"/> when they were not requested (no active webhook).
    /// </param>
    /// <returns>The check.</returns>
    public static StatusItem WebhooksItem(
        Readout<IReadOnlyList<WebhookResponse>> webhooks,
        Readout<IReadOnlyList<WebhookDeliveryResponse>>? deliveries)
    {
        ArgumentNullException.ThrowIfNull(webhooks);

        if (webhooks is not { State: ReadoutState.Read, Value: { } listed })
        {
            return StatusItem.NotRead(WebhooksId, WebhooksLabel, webhooks, KeysReadText);
        }

        HashSet<Guid> active = [.. listed.Where(webhook => webhook.IsActive).Select(webhook => webhook.Id)];
        if (active.Count == 0)
        {
            return Item(WebhooksId, WebhooksLabel, StatusState.None, "none set up");
        }

        if (deliveries is null)
        {
            // Not requested although an active webhook is listed: only a snapshot built by hand gets here.
            return Item(WebhooksId, WebhooksLabel, StatusState.Ok, "no failed deliveries");
        }

        if (deliveries is not { State: ReadoutState.Read, Value: { } returned })
        {
            return StatusItem.NotRead(WebhooksId, WebhooksLabel, deliveries, KeysReadText);
        }

        WebhookDeliveryResponse[] counted = [.. returned.Where(delivery => active.Contains(delivery.SubscriptionId))];
        int dead = counted.Count(delivery => HasStatus(delivery, "dead"));
        if (dead > 0)
        {
            string given = dead == 1
                ? "1 delivery was given up"
                : string.Create(CultureInfo.InvariantCulture, $"{dead} deliveries were given up");
            return Item(
                WebhooksId,
                WebhooksLabel,
                StatusState.Failed,
                given + string.Create(CultureInfo.InvariantCulture, $", among the newest {returned.Count}"),
                DeliveriesCommand);
        }

        int retrying = counted.Count(delivery => HasStatus(delivery, "pending") && !string.IsNullOrEmpty(delivery.LastError));
        if (retrying > 0)
        {
            string failed = retrying == 1
                ? "1 delivery failed and will be retried"
                : string.Create(CultureInfo.InvariantCulture, $"{retrying} deliveries failed and will be retried");
            return Item(WebhooksId, WebhooksLabel, StatusState.Attention, failed, DeliveriesCommand);
        }

        return Item(WebhooksId, WebhooksLabel, StatusState.Ok, "no failed deliveries");
    }

    /// <summary>
    /// The abuse check: <c>0 new reports</c> (ok), else the number of new reports (attention), <c>200 or
    /// more new reports</c> when the page was full.
    /// </summary>
    /// <param name="reports">The new abuse reports readout.</param>
    /// <returns>The check.</returns>
    public static StatusItem AbuseItem(Readout<IReadOnlyList<AbuseReportDetailResponse>> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        if (reports is not { State: ReadoutState.Read, Value: { } listed })
        {
            return StatusItem.NotRead(AbuseId, AbuseLabel, reports, LinksReadText);
        }

        int count = listed.Count;
        if (count == 0)
        {
            return Item(AbuseId, AbuseLabel, StatusState.Ok, "0 new reports");
        }

        string summary = count switch
        {
            1 => "1 new report",
            >= WorkspaceReader.AbuseReportLimit => string.Create(
                CultureInfo.InvariantCulture,
                $"{WorkspaceReader.AbuseReportLimit} or more new reports"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{count} new reports"),
        };
        return Item(AbuseId, AbuseLabel, StatusState.Attention, summary, AbuseCommand);
    }

    /// <summary>
    /// The display names of the stored checks of a domain that have a status, in the order HTTPS, Apple
    /// file, Android file.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <param name="status">The status, for example <see cref="DomainState.Failed"/>.</param>
    /// <returns>The names, for example <c>HTTPS</c> and <c>Apple file</c>.</returns>
    private static string[] KindsWith(DomainResponse domain, string status)
    {
        List<string> kinds = [];
        foreach (string kind in AssociationKinds)
        {
            string value = kind switch
            {
                DomainState.TlsKind => domain.TlsStatus,
                DomainState.AasaKind => domain.AasaStatus,
                _ => domain.AssetlinksStatus,
            };
            if (string.Equals(DomainState.Normalize(value ?? string.Empty), status, StringComparison.Ordinal))
            {
                kinds.Add(DomainState.KindName(kind));
            }
        }

        return [.. kinds];
    }

    /// <summary>Whether a delivery has a status, ignoring case and surrounding spaces.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="status">The status, lower case.</param>
    /// <returns><see langword="true"/> when it has the status.</returns>
    private static bool HasStatus(WebhookDeliveryResponse delivery, string status) =>
        string.Equals((delivery.Status ?? string.Empty).Trim(), status, StringComparison.OrdinalIgnoreCase);

    /// <summary>An item without further commands, or with the command to run next.</summary>
    /// <param name="id">The id.</param>
    /// <param name="label">The label.</param>
    /// <param name="state">The state.</param>
    /// <param name="summary">The text.</param>
    /// <param name="next">The command to run next, or <see langword="null"/>.</param>
    /// <returns>The item.</returns>
    private static StatusItem Item(string id, string label, StatusState state, string summary, string? next = null) =>
        new() { Id = id, Label = label, State = state, Summary = summary, Next = next };
}
