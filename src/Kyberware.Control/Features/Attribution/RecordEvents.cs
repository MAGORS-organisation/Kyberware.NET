using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;

using Kyberware.Domain.Analytics;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Repositories;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// What one <c>POST /v1/events</c> batch produced.
/// </summary>
/// <param name="Accepted">Events written to the event stream.</param>
/// <param name="Rejected">Events refused: an unknown type, an unusable timestamp, value or text, or the
/// consent mode <c>off</c>.</param>
/// <param name="DirectOpenAttributed">Whether a <c>link_open</c> in this batch produced a new
/// <c>direct_open</c> attribution.</param>
public readonly record struct EventBatchOutcome(int Accepted, int Rejected, bool DirectOpenAttributed);

/// <summary>
/// <c>POST /v1/events</c> — the SDK's report of what happened on the device.
/// </summary>
/// <remarks>
/// <para>
/// One event type carries the weight of this endpoint. When a link is opened on a device that has
/// the application installed and the association files verify, the operating system launches the
/// application directly and <b>no HTTP request reaches the engine at all</b>. That is the normal,
/// successful case — the case the whole product exists to produce — and it is invisible to the
/// server. Without the <c>link_open</c> event the click is never counted, re-engagement campaigns
/// cannot be measured, and the statistics are understated exactly where the campaign worked best.
/// Every other event type here is ordinary telemetry; this one is the difference between
/// a measurement product and a redirector.
/// </para>
/// <para>
/// A <c>link_open</c> whose URL resolves to one of the caller's own links is therefore an
/// attribution in its own right: match type <c>direct_open</c>, confidence exactly 1.00, because
/// the application is not guessing — it is reporting the URL the operating system handed it.
/// It obeys the same rule as every other match: one installation carries at most one
/// attribution, so a direct open never displaces a decision that is already there, and only ever
/// replaces a stored <c>none</c>.
/// </para>
/// <para>
/// Each event carries the <c>install_id</c>, and the consent mode <c>off</c> stores no identifier. A
/// tenant in this mode stores none of the events, and a <c>link_open</c> on a domain in this mode is
/// refused on its own. The other modes store what the application sends: the SDKs apply the consent
/// of the user before they send, unless the application switches this off.
/// </para>
/// <para>
/// <c>/v1/resolve</c> can tell the client the match that a <c>link_open</c> made, so an open is also a question whether a
/// slug exists. For a caller network that has limits, each slug that does not exist is charged to the same budget as on
/// <c>/v1/resolve-link</c>. When it is spent, an open makes no match until the minute is over. The batch is not refused: an
/// SDK would send it again and again, and the later events would wait behind it.
/// </para>
/// <para>
/// The event of such an open keeps its link, because no answer to an SDK tells it. But the reports count a direct open only by
/// its attribution, so they miss the direct opens of this network in this minute, and one client that guesses is enough for
/// this. The outcome <c>network_rate_limited</c> is the only sign. A hidden match here would open the test of slugs again:
/// <c>/v1/resolve</c> needs other writes for it than for a slug that does not exist, so the time of its answer would tell the
/// slug.
/// </para>
/// <para>
/// The batch is bounded, the events are validated one by one, and a bad event does not sink the
/// batch. An SDK that has been offline flushes a queue in one request; refusing all hundred events
/// because one carries an unknown type would lose ninety-nine good ones and give the integrator
/// nothing to debug with.
/// </para>
/// </remarks>
public sealed partial class RecordEvents
{
    /// <summary>Confidence of a direct open. It is an observation, not an estimate.</summary>
    private const decimal DirectOpenConfidence = 1.00m;

    /// <summary>
    /// Magnitude from which an event value is refused. Far above any real purchase and two orders
    /// below what the <c>numeric(18, 4)</c> columns downstream can hold.
    /// </summary>
    internal const decimal MaxEventValue = 1_000_000_000_000m;

    /// <summary>Evidence value recorded in place of a strategy name for a direct open.</summary>
    private const string DirectOpenStrategy = MatchTypeNames.DirectOpen;

    /// <summary>How far into the future a device clock may be and still be believed.</summary>
    internal static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    /// <summary>How far into the past an event timestamp may reach.</summary>
    /// <remarks>
    /// A queue flushed after a long offline period is normal; a timestamp from last year is either
    /// a broken device clock or a replay, and either way it would land in a reporting bucket that
    /// has already been rolled up and published.
    /// </remarks>
    internal static readonly TimeSpan PastTolerance = TimeSpan.FromDays(30);

    private readonly IAttributionStore _store;
    private readonly ISdkEventWriter _writer;
    private readonly AttributionRateLimiters _limiters;
    private readonly AttributionMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly AttributionOptions _options;
    private readonly ILogger<RecordEvents> _logger;

    /// <summary>
    /// Creates the use case.
    /// </summary>
    /// <param name="store">Storage seam for installations, attributions and links.</param>
    /// <param name="writer">Batch writer of the SDK event stream.</param>
    /// <param name="limiters">Has the budget for slugs that do not exist.</param>
    /// <param name="metrics">Instruments.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="options">Attribution options.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public RecordEvents(
        IAttributionStore store,
        ISdkEventWriter writer,
        AttributionRateLimiters limiters,
        AttributionMetrics metrics,
        TimeProvider timeProvider,
        IOptions<AttributionOptions> options,
        ILogger<RecordEvents> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(limiters);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _writer = writer;
        _limiters = limiters;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Records one batch.
    /// </summary>
    /// <param name="batch">The validated request body.</param>
    /// <param name="caller">The authenticated tenant and application.</param>
    /// <param name="limitedNetwork">Tenant and truncated network prefix of the caller, or <see langword="null"/> for an
    /// address that has no network limits (<see cref="AttributionRateLimiters.LimitsNetworkOf"/>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many events were taken and how many were refused.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is <see langword="null"/>.</exception>
    public async Task<EventBatchOutcome> ExecuteAsync(
        EventBatchDto batch,
        SdkCaller caller,
        string? limitedNetwork,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        ConsentMode tenantMode = await _store.GetTenantConsentModeAsync(caller.TenantId, cancellationToken);

        // The answer stays 202. An SDK cannot do anything about the consent mode, and with an error it would write a
        // warning for each batch.
        if (StoresNothing(tenantMode, domainOverride: null))
        {
            _metrics.Rejected(AttributionMetrics.ConsentOffOutcome);

            return new EventBatchOutcome(Accepted: 0, Rejected: batch.Events.Count, DirectOpenAttributed: false);
        }

        List<SdkEvent> accepted = new(batch.Events.Count);
        HashSet<Guid> ids = [];
        Dictionary<string, OwnDomain?> domains = new(StringComparer.Ordinal);
        Dictionary<ReportedLink, (AttributedLink? Link, bool MayTell)> links = [];
        (long LinkId, ReportedLink Url, DateTimeOffset At)? opened = null;
        bool guessingIsBlocked = false;
        int rejected = 0;

        foreach (EventDto candidate in batch.Events)
        {
            if (!SdkEventNames.TryParse(candidate.Type, out SdkEventType type))
            {
                // Fail closed: an unrecognised type is counted, never quietly filed as "custom".
                rejected++;
                continue;
            }

            if (!TryReadTimestamp(candidate.Ts, now, out DateTimeOffset occurredAt))
            {
                rejected++;
                continue;
            }

            if (HasUnstorableText(candidate))
            {
                // PostgreSQL has no U+0000 in a text. One such event must not fail the write of the whole batch.
                rejected++;
                continue;
            }

            if (candidate.Value is { } value && Math.Abs(value) >= MaxEventValue)
            {
                // The key that signs this request ships inside an app, so the number is whatever
                // anybody chooses to send. One absurd value must not be able to fail the write of the
                // whole batch, or to overflow the conversion totals every tenant's reports share.
                rejected++;
                continue;
            }

            long? linkId = null;
            ReportedLink? eventLink = null;

            if (type == SdkEventType.LinkOpen && LinkUrlParser.TryReadHost(candidate.Url, out string host))
            {
                OwnDomain? domain = await DomainAsync(host);

                // The event is about a visitor of this domain, and the domain stores no data about its visitors. The slug
                // does not matter, and it is not looked up yet, so the counters do not tell whether it exists. The state of
                // the domain does not matter either: the operating system opens the application without asking the edge.
                if (domain is not null && StoresNothing(tenantMode, domain.ConsentMode))
                {
                    rejected++;
                    continue;
                }

                // A link that is not servable (inactive, expired, scheduled, or quarantined) is treated exactly like a
                // URL that is not ours. A domain that is switched off has no servable link.
                if (domain is { IsActive: true }
                    && LinkUrlParser.TryParse(candidate.Url, out ReportedLink reported)
                    && await LinkAsync(reported) is ({ IsServable: true } link, var mayTell))
                {
                    linkId = link.Id;
                    eventLink = reported;

                    // The first match in the batch is the one the attribution is made from: a batch
                    // flushed after an offline period is ordered oldest first, so the first link
                    // open is the one that actually brought the user in.
                    if (mayTell)
                    {
                        opened ??= (link.Id, reported, occurredAt);
                    }
                }
            }

            accepted.Add(new SdkEvent
            {
                Id = IdOf(caller, batch.InstallId, candidate, occurredAt, ids),
                OccurredAt = occurredAt,
                TenantId = caller.TenantId,
                AppId = caller.AppId,
                InstallId = batch.InstallId,
                Type = type,
                Name = ClippedText.Of(candidate.Name, ClippedText.EventNameLength),

                // The URL is kept only when it resolved to one of our links, and then only as the
                // canonical short form. A URL that is not ours is not our data to store.
                Url = CanonicalUrl(eventLink),
                Value = candidate.Value,
                Currency = NormalizeCurrency(candidate.Currency),
                LinkId = linkId,
                ClickId = null,
                Properties = candidate.Properties,
            });
        }

        if (guessingIsBlocked)
        {
            _metrics.Rejected(AttributionMetrics.NetworkRateLimitedOutcome);
        }

        // A batch without a usable event leaves no trace of the installation either.
        if (accepted.Count == 0)
        {
            return new EventBatchOutcome(Accepted: 0, rejected, DirectOpenAttributed: false);
        }

        Install install = await _store.GetOrCreateInstallAsync(
            new Install
            {
                TenantId = caller.TenantId,
                AppId = caller.AppId,
                InstallId = batch.InstallId,
                FirstOpenAt = now,
                Platform = NormalizePlatform(batch.Platform),
                AppVersion = ClippedText.Of(batch.AppVersion, ClippedText.AppVersionLength),

                // No referrer here. This endpoint is not the deferred path, and storing a referrer
                // the caller happened to attach would put a click identifier on the row without
                // the consent decision that /v1/resolve makes before it does the same thing.
                RawReferrer = null,
                CreatedAt = now,
            },
            cancellationToken);

        await _writer.WriteBatchAsync(accepted, cancellationToken);

        bool attributed = false;

        if (opened is { } open)
        {
            attributed = await AttributeDirectOpenAsync(
                install,
                caller,
                open.LinkId,
                open.Url,
                open.At,
                now,
                cancellationToken);
        }

        return new EventBatchOutcome(accepted.Count, rejected, attributed);

        // One batch often has the same link more than once.
        async Task<OwnDomain?> DomainAsync(string host)
        {
            if (!domains.TryGetValue(host, out OwnDomain? domain))
            {
                domain = await _store.FindDomainAsync(caller.TenantId, host, cancellationToken);
                domains[host] = domain;
            }

            return domain;
        }

        async Task<(AttributedLink? Link, bool MayTell)> LinkAsync(ReportedLink reported)
        {
            if (!links.TryGetValue(reported, out (AttributedLink? Link, bool MayTell) found))
            {
                AttributedLink? link = await _store.FindLinkByHostAndSlugAsync(reported.Host, reported.Slug, cancellationToken);

                // After the look-up, because batches that arrive together would all pass a question before it.
                guessingIsBlocked = guessingIsBlocked
                    || (limitedNetwork is not null
                        && !await _limiters.MayTellAsync(limitedNetwork, reported, exists: link is not null, cancellationToken));

                found = (link is not null && link.TenantId == caller.TenantId ? link : null, !guessingIsBlocked);
                links[reported] = found;
            }

            return found;
        }
    }

    /// <summary>
    /// Gives an event its identifier. An SDK that got no answer sends the event again with the same time, and the writer stores
    /// an identifier only one time. Thus the identifier of an event with a time comes from its content.
    /// </summary>
    /// <param name="caller">The authenticated tenant and application.</param>
    /// <param name="installId">The installation.</param>
    /// <param name="candidate">The event as the SDK sent it.</param>
    /// <param name="occurredAt">The instant to store.</param>
    /// <param name="ids">The identifiers of this batch. An app can report two equal events in one millisecond, and both count.</param>
    /// <returns>A UUID of version 7.</returns>
    internal static Guid IdOf(SdkCaller caller, string installId, EventDto candidate, DateTimeOffset occurredAt, HashSet<Guid> ids)
    {
        if (candidate.Ts is null)
        {
            return Guid.CreateVersion7(occurredAt);
        }

        // In JSON, two different events never have the same text. The properties are sorted, because Swift gives them in a
        // different order after each start of the app.
        EventDto content = candidate with
        {
            Ts = occurredAt,
            Properties = candidate.Properties is { } properties
                ? new OrderedDictionary<string, string>(properties.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                : null,
        };
        byte[] input =
        [
            .. SHA256.HashData(
            [
                .. caller.TenantId.ToByteArray(),
                .. caller.AppId.ToByteArray(),
                .. JsonSerializer.SerializeToUtf8Bytes(
                    new EventBatchDto { InstallId = installId, Events = [content] },
                    AttributionJsonContext.Default.EventBatchDto),
            ]),
            0, // How many equal events the batch has before this one.
        ];
        byte[] id = Guid.CreateVersion7(occurredAt).ToByteArray(bigEndian: true);

        while (true)
        {
            // The first six bytes stay, because they are the time. The version and the variant have fixed bits.
            SHA256.HashData(input).AsSpan(0, 10).CopyTo(id.AsSpan(6));
            id[6] = (byte)((id[6] & 0x0F) | 0x70);
            id[8] = (byte)((id[8] & 0x3F) | 0x80);
            Guid result = new(id, bigEndian: true);

            if (ids.Add(result))
            {
                return result;
            }

            input[^1]++;
        }
    }

    /// <summary>Whether a text of the event has the character U+0000, which PostgreSQL cannot store.</summary>
    /// <param name="candidate">The event as received.</param>
    /// <returns><see langword="true"/> when the event cannot be stored.</returns>
    private static bool HasUnstorableText(EventDto candidate) =>
        (candidate.Name?.Contains('\0') ?? false)
        || (candidate.Properties?.Any(static property => property.Key.Contains('\0') || (property.Value?.Contains('\0') ?? false)) ?? false);

    /// <summary>Whether the consent mode forbids each identifier, so that no SDK data may be stored.</summary>
    /// <param name="tenantMode">The consent mode of the tenant.</param>
    /// <param name="domainOverride">The override of the domain of an opened link, if any.</param>
    /// <returns><see langword="true"/> under the effective consent mode <c>off</c>.</returns>
    private static bool StoresNothing(ConsentMode tenantMode, ConsentMode? domainOverride) =>
        ConsentGate.Evaluate(tenantMode, domainOverride, signal: null).EffectiveMode == ConsentMode.Off;

    /// <summary>
    /// Records the attribution a direct open earns.
    /// </summary>
    /// <param name="install">The installation row.</param>
    /// <param name="caller">The authenticated tenant and application.</param>
    /// <param name="linkId">The link the reported URL resolved to.</param>
    /// <param name="reported">The reported URL, already reduced to host and slug.</param>
    /// <param name="openedAt">When the device opened the link.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when this call created the attribution.</returns>
    /// <remarks>
    /// <para>
    /// Apart from the consent mode <c>off</c>, which drops the event before it comes here, no consent
    /// gate stands in front of this, and the reason is worth stating rather than assuming. The
    /// deferred strategies join an anonymous web click to an installation across two
    /// sessions and two contexts, which is what the <c>full</c> consent mode covers and what ePrivacy
    /// art. 5(3) puts behind documented consent. A direct open joins nothing: the operating system
    /// handed the application a URL, the application reports the URL it was given, and the engine
    /// looks up which of the tenant's own links it is. No click is read, no device signal is
    /// touched, no identifier crosses a context — the consent decision is still recorded in the
    /// evidence so the reasoning is auditable, but it does not gate the record.
    /// </para>
    /// <para>
    /// The two uniqueness rules still hold. An installation that already carries a real
    /// match keeps it, because a deferred deterministic match explains where the install came from
    /// and a later direct open only says the application was opened again. A stored <c>none</c> is
    /// replaced, because a direct open is deterministic evidence the earlier decision did not
    /// have. <c>click_id</c> stays null: there was no click.
    /// </para>
    /// <para>
    /// The attribution has the time of the open, because the reports count the conversions that came after it. The SDKs send
    /// the open some seconds later, together with the next events, and after an offline period much later. With the time of
    /// the request, no conversion of the same batch would count. The clock of a device can be fast, so the time is never
    /// later than the request.
    /// </para>
    /// </remarks>
    private async Task<bool> AttributeDirectOpenAsync(
        Install install,
        SdkCaller caller,
        long linkId,
        ReportedLink reported,
        DateTimeOffset openedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        AttributionRecord? stored = await _store.FindAttributionByInstallAsync(install.Id, cancellationToken);

        if (stored is not null && !string.Equals(stored.MatchType, MatchTypeNames.None, StringComparison.Ordinal))
        {
            return false;
        }

        AttributionEvidence evidence = new AttributionEvidence()
            .With(AttributionEvidence.StrategyKey, DirectOpenStrategy)
            .With(AttributionEvidence.OpenedUrlKey, CanonicalUrl(reported))
            .With(AttributionEvidence.ConsentKey, "direct_open_first_party");

        AttributionRecord record = new()
        {
            TenantId = caller.TenantId,
            InstallId = install.Id,
            ClickId = null,
            LinkId = linkId,
            MatchType = MatchTypeNames.DirectOpen,
            Confidence = DirectOpenConfidence,
            MatchedAt = openedAt < now ? openedAt : now,
            WindowSeconds = null,
            Evidence = AttributionEvidence.ToJson(evidence.ToDictionary()),
        };

        AttributionCommitResult commit = stored is null
            ? await _store.TryCreateAttributionAtomicAsync(
                record,
                refusal: null,
                claimCode: null,
                WebhookEvents.AttributionCreated,
                now,
                created => WebhookEvents.Render(created, install.InstallId, caller.AppId),
                cancellationToken)
            : await _store.TryUpgradeNoneAttributionAtomicAsync(
                record,
                claimCode: null,
                WebhookEvents.AttributionCreated,
                now,
                upgraded => WebhookEvents.Render(upgraded, install.InstallId, caller.AppId),
                cancellationToken);

        AttributionWriteResult write = commit.Write;

        if (write.Outcome != AttributionOutcome.Created || write.Record is null)
        {
            // Another call won the race, or the store refused. Either way the installation already
            // carries the decision that stands, and this call adds nothing.
            return false;
        }

        // attribution.created was written to the outbox inside the attribution transaction.
        _metrics.Decision(MatchTypeNames.DirectOpen, DirectOpenConfidence);

        LogDirectOpen(_logger, caller.TenantId, linkId);

        return true;
    }

    /// <summary>
    /// Decides which instant an event happened at.
    /// </summary>
    /// <param name="reported">The instant the device reported, or <see langword="null"/>.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="occurredAt">The instant to store.</param>
    /// <returns><see langword="false"/> when the reported instant is unusable.</returns>
    /// <remarks>
    /// An absent timestamp means "on arrival", which is the documented contract. A timestamp
    /// outside the tolerances is refused rather than clamped: clamping would move a device's clock
    /// error into a reporting bucket silently, and the integrator would never learn that the clock
    /// is wrong.
    /// </remarks>
    private static bool TryReadTimestamp(DateTimeOffset? reported, DateTimeOffset now, out DateTimeOffset occurredAt)
    {
        if (reported is not { } value)
        {
            occurredAt = now;
            return true;
        }

        occurredAt = value.ToUniversalTime();

        return occurredAt <= now + FutureTolerance && occurredAt >= now - PastTolerance;
    }

    /// <summary>Renders the canonical short URL of a reported link, without query or fragment.</summary>
    private static string? CanonicalUrl(ReportedLink? reported) => reported is { } value
        ? string.Create(CultureInfo.InvariantCulture, $"https://{value.Host}/{value.Slug}")
        : null;

    /// <summary>Stored spelling of the platform an event batch was reported from.</summary>
    private static string NormalizePlatform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "ios" => "ios",
            "android" => "android",
            "desktop" => "desktop",
            "other" => "other",
            _ => "unknown",
        };
    }

    /// <summary>Normalizes an ISO 4217 code, dropping anything that is not one.</summary>
    private static string? NormalizeCurrency(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();

        if (trimmed.Length != 3)
        {
            return null;
        }

        foreach (char character in trimmed)
        {
            if (!char.IsAsciiLetter(character))
            {
                return null;
            }
        }

        return trimmed.ToUpperInvariant();
    }

    /// <summary>Largest event batch this use case will look at, from configuration.</summary>
    /// <remarks>
    /// Exposed so the endpoint can refuse an oversized batch before deserializing it fully, which
    /// is the cheaper place to say no.
    /// </remarks>
    public int MaxRequestBytes => _options.MaxRequestBytes;

    [LoggerMessage(
        EventId = 5303,
        Level = LogLevel.Debug,
        Message = "A direct open reported by tenant {TenantId} was attributed to link {LinkId} with confidence 1.00.")]
    private static partial void LogDirectOpen(ILogger logger, Guid tenantId, long linkId);
}
