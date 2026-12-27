using Kyberware.Domain.Ports;

using Microsoft.Extensions.Options;

namespace Kyberware.Persistence.Repositories;

/// <summary>
/// Reads and writes webhook subscriptions and their delivery queue (the transactional outbox).
/// </summary>
/// <remarks>
/// The outbox is a table rather than a queue for one reason: a postback must not be promised for an
/// event whose transaction later rolls back. A producer builds the rows with
/// <see cref="PrepareDeliveriesAsync"/> and saves them in the same transaction as the change that
/// caused them, so the two are atomic, and the worker picks them up afterwards. There is
/// deliberately no method that enqueues an event on its own: it would commit separately from the
/// state change.
/// </remarks>
public sealed class WebhookRepository : IWebhookReplayStore
{
    /// <summary>The order of the subscriptions: newest first.</summary>
    public static readonly PageOrder<WebhookSubscription> Order =
        PageOrder.Descending("webhooks", (WebhookSubscription s) => s.CreatedAt, s => s.Id);

    /// <summary>The order of the deliveries: newest first.</summary>
    public static readonly PageOrder<WebhookDelivery> DeliveryOrder =
        PageOrder.Descending("webhook-deliveries", (WebhookDelivery d) => d.CreatedAt, d => d.Id);

    /// <summary>Delivery state of a row waiting to be sent.</summary>
    public const string PendingStatus = "pending";

    /// <summary>Delivery state of a row that was accepted by the endpoint.</summary>
    public const string DeliveredStatus = "delivered";

    /// <summary>Delivery state of a row that exhausted its retries.</summary>
    public const string DeadStatus = "dead";

    private readonly KyberwareDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<KyberwarePersistenceOptions> _options;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="timeProvider">Clock used for scheduling and leases.</param>
    /// <param name="options">Persistence options, for the claim lease.</param>
    public WebhookRepository(
        KyberwareDbContext db,
        TimeProvider timeProvider,
        IOptions<KyberwarePersistenceOptions> options)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);

        _db = db;
        _timeProvider = timeProvider;
        _options = options;
    }

    /// <summary>Lists the subscriptions of the tenant in scope.</summary>
    /// <param name="includeDeleted">Whether the removed subscriptions are listed too.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The subscriptions, newest first.</returns>
    public Task<PagedResponse<WebhookSubscription>> ListSubscriptionsAsync(
        bool includeDeleted,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<WebhookSubscription> query = _db.WebhookSubscriptions.AsNoTracking();

        if (!includeDeleted)
        {
            query = query.Where(s => s.IsActive);
        }

        return query.ToPageAsync(Order, page, cancellationToken);
    }

    /// <summary>Registers a subscription for the tenant in scope, up to a number of active ones.</summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="maximumActive">The most active subscriptions that the tenant may have.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The stored subscription, or <see langword="null"/> when the tenant already has that many active ones.
    /// </returns>
    /// <remarks>
    /// Only active subscriptions count. Deleting a subscription deactivates it and keeps the row for its delivery
    /// history, so counting every row would let a tenant that has ever created and removed the maximum never create
    /// another.
    /// </remarks>
    public Task<WebhookSubscription?> AddSubscriptionAsync(
        WebhookSubscription subscription,
        int maximumActive,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumActive);

        return _db.InTransactionAsync(
            async token =>
            {
                // Two requests at the same moment would each count without the other one. The lock on the tenant makes
                // them take turns. A new link or key does not wait for it, because it takes only a key share lock.
                _ = await _db.Tenants
                    .FromSql($"SELECT * FROM tenants WHERE id = {_db.TenantFilterValue} FOR NO KEY UPDATE")
                    .Select(t => t.Id)
                    .ToListAsync(token);

                if (await _db.WebhookSubscriptions.CountAsync(s => s.IsActive, token) >= maximumActive)
                {
                    return null;
                }

                _db.WebhookSubscriptions.Add(subscription);
                await _db.SaveChangesAsync(token);

                return subscription;
            },
            cancellationToken);
    }

    /// <summary>Stops delivering to a subscription of the tenant in scope.</summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a row was updated.</returns>
    public async Task<bool> DeactivateSubscriptionAsync(
        Guid subscriptionId,
        CancellationToken cancellationToken)
    {
        WebhookSubscription? subscription = await _db.WebhookSubscriptions
            .FirstOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken);

        if (subscription is null)
        {
            return false;
        }

        subscription.IsActive = false;
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Builds one pending delivery per active subscription of the tenant that asked for the event
    /// type, without adding them to the context or saving them.
    /// </summary>
    /// <param name="db">The control-plane context.</param>
    /// <param name="tenantId">Tenant the event belongs to.</param>
    /// <param name="eventType">Event type.</param>
    /// <param name="payloadJson">Serialized payload, stored as given.</param>
    /// <param name="now">The instant the deliveries are created and first due.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The delivery rows, possibly none.</returns>
    /// <remarks>
    /// The rows are returned, not saved, so that a repository or store writes them in the
    /// transaction of the change that caused the event, which is what makes the outbox an outbox: a
    /// postback is never promised for a change that rolled back.
    /// </remarks>
    public static async Task<List<WebhookDelivery>> PrepareDeliveriesAsync(
        KyberwareDbContext db,
        Guid tenantId,
        string eventType,
        string payloadJson,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        List<Guid> subscriptionIds;

        using (db.BeginCrossTenantScope("the subscriptions are those of the tenant named by the event"))
        {
            subscriptionIds = await db.WebhookSubscriptions
                .AsNoTracking()
                .AcrossTenants()
                .Where(s => s.TenantId == tenantId && s.IsActive && s.EventTypes.Contains(eventType))
                .Select(s => s.Id)
                .ToListAsync(ct);
        }

        List<WebhookDelivery> deliveries = new(subscriptionIds.Count);

        foreach (Guid subscriptionId in subscriptionIds)
        {
            deliveries.Add(new WebhookDelivery
            {
                TenantId = tenantId,
                SubscriptionId = subscriptionId,
                EventType = eventType,
                Payload = payloadJson,
                Attempt = 0,
                Status = PendingStatus,
                NextAttemptAt = now,
                CreatedAt = now,
            });
        }

        return deliveries;
    }

    /// <summary>
    /// Claims a batch of deliveries that are due, so that no other worker takes the same rows.
    /// </summary>
    /// <param name="batchSize">Maximum number of deliveries to claim.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The claimed deliveries, with the attempt counter already incremented.</returns>
    /// <remarks>
    /// <para>
    /// The claim is a compare and swap on <c>(id, attempt)</c>: the row is read, then updated only
    /// if the attempt counter is still what was read. Exactly one worker wins each row; the losers
    /// see zero rows affected and move on. The winner pushes <c>next_attempt_at</c> a lease into the
    /// future, so a worker that dies mid-flight releases its rows by expiry rather than by holding
    /// them forever.
    /// </para>
    /// <para>
    /// <c>SELECT … FOR UPDATE SKIP LOCKED</c> would express the same thing in one statement, but EF
    /// Core composes a raw SQL query into a subquery in order to apply the query filters, and
    /// <c>UPDATE … RETURNING</c> is not valid in that position. Dropping the filters to get around
    /// it is exactly the trade this project refuses to make, and the delivery worker handles tens of
    /// rows a second, not thousands.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<WebhookDelivery>> ClaimDueAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "the delivery worker drains the queue of every tenant");

        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset leaseUntil = now.AddSeconds(_options.Value.WebhookLeaseSeconds);

        List<WebhookDelivery> candidates = await _db.WebhookDeliveries
            .AsNoTracking()
            .AcrossTenants()
            .Where(d => d.Status == PendingStatus && d.NextAttemptAt != null && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        List<WebhookDelivery> claimed = new(candidates.Count);

        foreach (WebhookDelivery candidate in candidates)
        {
            int observedAttempt = candidate.Attempt;

            int affected = await _db.WebhookDeliveries
                .AcrossTenants()
                .Where(d => d.Id == candidate.Id
                    && d.Attempt == observedAttempt
                    && d.Status == PendingStatus)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(d => d.Attempt, observedAttempt + 1)
                        .SetProperty(d => d.NextAttemptAt, leaseUntil),
                    cancellationToken);

            if (affected == 1)
            {
                candidate.Attempt = observedAttempt + 1;
                candidate.NextAttemptAt = leaseUntil;
                claimed.Add(candidate);
            }
        }

        return claimed;
    }

    /// <summary>Records a successful delivery.</summary>
    /// <param name="deliveryId">The delivery.</param>
    /// <param name="responseCode">HTTP status returned by the endpoint.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written.</returns>
    public async Task<int> MarkDeliveredAsync(
        Guid deliveryId,
        int responseCode,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "the delivery worker drains the queue of every tenant");

        DateTimeOffset now = _timeProvider.GetUtcNow();

        return await _db.WebhookDeliveries
            .AcrossTenants()
            .Where(d => d.Id == deliveryId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(d => d.Status, DeliveredStatus)
                    .SetProperty(d => d.ResponseCode, responseCode)
                    .SetProperty(d => d.DeliveredAt, now)
                    .SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(d => d.LastError, (string?)null),
                cancellationToken);
    }

    /// <summary>Records a failed attempt and schedules the next one, or gives up.</summary>
    /// <param name="deliveryId">The delivery.</param>
    /// <param name="responseCode">HTTP status returned, when there was one.</param>
    /// <param name="error">Short description of the failure. Never the request headers, which carry
    /// the signature and any customer credentials.</param>
    /// <param name="nextAttemptAt">When to try again, or <see langword="null"/> when giving up.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written.</returns>
    public async Task<int> MarkFailedAsync(
        Guid deliveryId,
        int? responseCode,
        string? error,
        DateTimeOffset? nextAttemptAt,
        CancellationToken cancellationToken)
    {
        using CrossTenantScope scope = _db.BeginCrossTenantScope(
            "the delivery worker drains the queue of every tenant");

        string status = nextAttemptAt is null ? DeadStatus : PendingStatus;

        return await _db.WebhookDeliveries
            .AcrossTenants()
            .Where(d => d.Id == deliveryId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(d => d.Status, status)
                    .SetProperty(d => d.ResponseCode, responseCode)
                    .SetProperty(d => d.LastError, error)
                    .SetProperty(d => d.NextAttemptAt, nextAttemptAt),
                cancellationToken);
    }

    /// <summary>Reads the recent deliveries of the tenant in scope, for the customer's own view.</summary>
    /// <param name="subscriptionId">Restrict to one subscription, or <see langword="null"/>.</param>
    /// <param name="page">Which page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The deliveries, newest first.</returns>
    public Task<PagedResponse<WebhookDelivery>> ListDeliveriesAsync(
        Guid? subscriptionId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<WebhookDelivery> query = _db.WebhookDeliveries.AsNoTracking();

        if (subscriptionId is Guid id)
        {
            query = query.Where(d => d.SubscriptionId == id);
        }

        return query.ToPageAsync(DeliveryOrder, page, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WebhookSingleReplayResult> ReplayDeliveryAsync(
        Guid deliveryId,
        CancellationToken cancellationToken)
    {
        WebhookDelivery? delivery = await _db.WebhookDeliveries
            .FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken);

        if (delivery is null)
        {
            return new WebhookSingleReplayResult(WebhookReplayStatus.NotFound);
        }

        bool activeSubscription = await _db.WebhookSubscriptions
            .AsNoTracking()
            .AnyAsync(s => s.Id == delivery.SubscriptionId && s.IsActive, cancellationToken);

        if (!activeSubscription)
        {
            return new WebhookSingleReplayResult(WebhookReplayStatus.SubscriptionInactive);
        }

        if (string.Equals(delivery.Status, DeliveredStatus, StringComparison.Ordinal))
        {
            return new WebhookSingleReplayResult(WebhookReplayStatus.AlreadyDelivered);
        }

        delivery.Status = PendingStatus;
        delivery.Attempt = 0;
        delivery.NextAttemptAt = _timeProvider.GetUtcNow();
        delivery.LastError = null;
        delivery.ResponseCode = null;

        await _db.SaveChangesAsync(cancellationToken);

        return new WebhookSingleReplayResult(WebhookReplayStatus.Replayed, delivery.Id);
    }

    /// <inheritdoc />
    public async Task<WebhookBatchReplayResult> ReplayDeadDeliveriesAsync(
        Guid? subscriptionId,
        int limit,
        CancellationToken cancellationToken)
    {
        int boundedLimit = Math.Clamp(limit, 1, 500);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        // No AsNoTracking here. It would hold for the whole query this becomes a part of, and the
        // deliveries would be reported as replayed without ever being saved.
        IQueryable<Guid> activeSubscriptions = _db.WebhookSubscriptions
            .Where(s => s.IsActive)
            .Select(s => s.Id);

        if (subscriptionId is { } subId)
        {
            activeSubscriptions = activeSubscriptions.Where(id => id == subId);
        }

        List<WebhookDelivery> candidates = await _db.WebhookDeliveries
            .Where(d => d.Status == DeadStatus && activeSubscriptions.Contains(d.SubscriptionId))
            .OrderByDescending(d => d.CreatedAt)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return new WebhookBatchReplayResult([]);
        }

        List<Guid> replayedIds = new(candidates.Count);

        foreach (WebhookDelivery delivery in candidates)
        {
            delivery.Status = PendingStatus;
            delivery.Attempt = 0;
            delivery.NextAttemptAt = now;
            delivery.LastError = null;
            delivery.ResponseCode = null;
            replayedIds.Add(delivery.Id);
        }

        await _db.SaveChangesAsync(cancellationToken);

        return new WebhookBatchReplayResult(replayedIds);
    }
}
