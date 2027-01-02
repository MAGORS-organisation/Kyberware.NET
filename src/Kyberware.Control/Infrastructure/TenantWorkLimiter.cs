namespace Kyberware.Control.Infrastructure;

/// <summary>Limits how much work of one kind runs at the same time, for each tenant and for this replica.</summary>
/// <remarks>
/// <para>
/// Work that finds no free place waits in a queue. A free place goes to the tenant with the least work that runs, and to the
/// first work of this tenant in the queue. Thus some busy tenants cannot stop the others. Work in the queue holds nothing that
/// others need.
/// </para>
/// <para>
/// Background work, for example a poll of a stream, has a smaller limit of its own inside the limit of the tenant.
/// </para>
/// <para>
/// Work can have a last part that needs nothing of the other tenants except some memory, for example an answer that its client
/// reads. <see cref="WorkPlace.EndSharedPart"/> then gives the place back to the replica, and the work counts only for its tenant.
/// </para>
/// </remarks>
/// <param name="perTenant">The most work of one tenant at the same time.</param>
/// <param name="perReplica">The most work of all tenants at the same time.</param>
/// <param name="backgroundPerTenant">The most background work of one tenant at the same time.</param>
/// <param name="queuePerTenant">How much work of one tenant can wait. Background work does not count.</param>
/// <param name="waitsForOwnWork">Whether work can wait for other work of its own tenant. If not, it waits only while all places of
/// the replica are in use, and it gets no place at once when its tenant has reached its limit.</param>
/// <param name="timeProvider">Clock that measures the wait.</param>
internal sealed class TenantWorkLimiter(
    int perTenant,
    int perReplica,
    int backgroundPerTenant,
    int queuePerTenant,
    bool waitsForOwnWork,
    TimeProvider timeProvider)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<Waiter> _queue = [];
    private readonly Dictionary<Guid, Load> _tenants = [];
    private int _active;

    /// <summary>Takes a place, and waits for it when none is free.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="patience">The longest wait. With zero, the work does not wait.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place, which the caller disposes, or <see langword="null"/> when the queue is full or the wait was too long.</returns>
    internal Task<WorkPlace?> EnterAsync(Guid tenantId, TimeSpan patience, CancellationToken cancellationToken) =>
        EnterAsync(tenantId, isBackground: false, patience, cancellationToken);

    /// <summary>Takes a place for background work, and waits for it as long as necessary.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The place, which the caller disposes.</returns>
    internal async Task<WorkPlace> EnterInBackgroundAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await EnterAsync(tenantId, isBackground: true, Timeout.InfiniteTimeSpan, cancellationToken))!;

    private async Task<WorkPlace?> EnterAsync(
        Guid tenantId,
        bool isBackground,
        TimeSpan patience,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Waiter waiter = new(tenantId, isBackground);

        lock (_gate)
        {
            Load load = LoadOf(tenantId);

            // Each free place went to the queue already. Thus nobody in the queue can use a place that is free now.
            if (HasPlace(load, isBackground))
            {
                Start(load, waiter);
                return PlaceOf(waiter);
            }

            if (!isBackground
                && (patience == TimeSpan.Zero
                    || load.WaitingInForeground >= queuePerTenant
                    || (!waitsForOwnWork && load.Active >= perTenant)))
            {
                ForgetWhenIdle(tenantId, load);
                return null;
            }

            load.Waiting++;
            load.WaitingInForeground += isBackground ? 0 : 1;
            _ = _queue.AddLast(waiter);
        }

        try
        {
            await waiter.Started.Task.WaitAsync(patience, timeProvider, cancellationToken);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            bool isWaiting;

            lock (_gate)
            {
                isWaiting = _queue.Remove(waiter);

                if (isWaiting)
                {
                    Leave(waiter);
                }
            }

            // The place can come at the same instant as the end of the wait.
            if (exception is TimeoutException)
            {
                return isWaiting ? null : PlaceOf(waiter);
            }

            if (!isWaiting)
            {
                Release(waiter, endsSharedPart: true, ends: true);
            }

            throw;
        }

        return PlaceOf(waiter);
    }

    private WorkPlace PlaceOf(Waiter waiter) =>
        new((endsSharedPart, ends) => Release(waiter, endsSharedPart, ends));

    private Load LoadOf(Guid tenantId)
    {
        if (!_tenants.TryGetValue(tenantId, out Load? load))
        {
            load = new Load();
            _tenants.Add(tenantId, load);
        }

        return load;
    }

    private bool HasPlace(Load load, bool isBackground) =>
        _active < perReplica && load.Active < perTenant && (!isBackground || load.Background < backgroundPerTenant);

    private void Start(Load load, Waiter waiter)
    {
        _active++;
        load.Active++;
        load.Background += waiter.IsBackground ? 1 : 0;
    }

    /// <summary>Counts that work does not wait anymore.</summary>
    private void Leave(Waiter waiter)
    {
        Load load = _tenants[waiter.TenantId];
        load.Waiting--;
        load.WaitingInForeground -= waiter.IsBackground ? 0 : 1;
        ForgetWhenIdle(waiter.TenantId, load);
    }

    private void Release(Waiter waiter, bool endsSharedPart, bool ends)
    {
        lock (_gate)
        {
            Load load = _tenants[waiter.TenantId];
            _active -= endsSharedPart ? 1 : 0;
            load.Active -= ends ? 1 : 0;
            load.Background -= ends && waiter.IsBackground ? 1 : 0;

            while (Next() is { } next)
            {
                _queue.Remove(next);
                Start(_tenants[next.Value.TenantId], next.Value);
                Leave(next.Value);
                next.Value.Started.SetResult();
            }

            ForgetWhenIdle(waiter.TenantId, load);
        }
    }

    /// <summary>The work that gets the next free place, or <see langword="null"/> when nobody in the queue can use one.</summary>
    private LinkedListNode<Waiter>? Next()
    {
        LinkedListNode<Waiter>? next = null;
        int least = int.MaxValue;

        for (LinkedListNode<Waiter>? node = _queue.First; node is not null && least > 0; node = node.Next)
        {
            Load load = _tenants[node.Value.TenantId];

            if (load.Active < least && HasPlace(load, node.Value.IsBackground))
            {
                next = node;
                least = load.Active;
            }
        }

        return next;
    }

    private void ForgetWhenIdle(Guid tenantId, Load load)
    {
        if (load is { Active: 0, Waiting: 0 })
        {
            _ = _tenants.Remove(tenantId);
        }
    }

    private sealed class Load
    {
        public int Active { get; set; }

        public int Background { get; set; }

        public int Waiting { get; set; }

        public int WaitingInForeground { get; set; }
    }

    private sealed class Waiter(Guid tenantId, bool isBackground)
    {
        public Guid TenantId { get; } = tenantId;

        public bool IsBackground { get; } = isBackground;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
