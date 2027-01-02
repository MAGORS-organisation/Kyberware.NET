using Kyberware.Control.Infrastructure;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>Who gets a place, who waits, and who is refused, when all tenants share one database.</summary>
public sealed class TenantWorkLimiterTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    private readonly Guid _busy = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATenantAtItsLimit_Waits_AndAnotherTenantDoesNot()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 2, perReplica: 3);
        IDisposable first = await EnterAsync(limiter, _busy);
        using IDisposable second = await EnterAsync(limiter, _busy);

        Task<WorkPlace?> waiting = limiter.EnterAsync(_busy, Long, Ct);
        using IDisposable other = await EnterAsync(limiter, _other);

        Assert.False(waiting.IsCompleted);
        first.Dispose();
        using IDisposable? third = await waiting.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(third);
    }

    [Fact]
    public async Task AFreePlace_GoesToTheFirstOneThatCanUseIt()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 1, perReplica: 2);
        using IDisposable busy = await EnterAsync(limiter, _busy);
        IDisposable stranger = await EnterAsync(limiter, Guid.NewGuid());

        Task<WorkPlace?> ofBusy = limiter.EnterAsync(_busy, Long, Ct);
        Task<WorkPlace?> ofOther = limiter.EnterAsync(_other, Long, Ct);
        stranger.Dispose();

        using IDisposable? place = await ofOther.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(place);
        Assert.False(ofBusy.IsCompleted);
        busy.Dispose();
        using IDisposable? late = await ofBusy.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(late);
    }

    /// <summary>Busy tenants that ask again and again must not keep a tenant that asks once out of its place.</summary>
    [Fact]
    public async Task AFreePlace_GoesToTheTenantWithTheLeastWork()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 2, perReplica: 2);
        IDisposable first = await EnterAsync(limiter, _busy);
        IDisposable second = await EnterAsync(limiter, _busy);
        Task<WorkPlace?>[] ofBusy = [.. Enumerable.Range(0, 5).Select(_ => limiter.EnterAsync(_busy, Long, Ct))];
        Task<WorkPlace?> ofOther = limiter.EnterAsync(_other, Long, Ct);

        first.Dispose();

        using IDisposable? place = await ofOther.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(place);
        Assert.All(ofBusy, waiting => Assert.False(waiting.IsCompleted));

        // The requests of one tenant keep their order.
        second.Dispose();
        using IDisposable? next = await ofBusy[0].WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(next);
        Assert.False(ofBusy[1].IsCompleted);
    }

    [Fact]
    public async Task WorkThatDoesNotWaitForItsOwnTenant_WaitsOnlyForAPlaceOfTheReplica()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 1, perReplica: 1, queue: 1, waitsForOwnWork: false);
        IDisposable busy = await EnterAsync(limiter, _busy);

        Assert.Null(await limiter.EnterAsync(_busy, Long, Ct));
        Task<WorkPlace?> waiting = limiter.EnterAsync(_other, Long, Ct);
        Assert.Null(await limiter.EnterAsync(_other, Long, Ct));
        Assert.False(waiting.IsCompleted);

        busy.Dispose();
        using IDisposable? place = await waiting.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(place);
    }

    [Fact]
    public async Task AfterItsSharedPart_WorkCountsOnlyForItsOwnTenant()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 1, perReplica: 1);
        WorkPlace first = await limiter.EnterAsync(_busy, TimeSpan.Zero, Ct) ?? throw new InvalidOperationException("No place is free.");
        Task<WorkPlace?> ofBusy = limiter.EnterAsync(_busy, Long, Ct);
        Task<WorkPlace?> ofOther = limiter.EnterAsync(_other, Long, Ct);

        first.EndSharedPart();
        first.EndSharedPart();
        WorkPlace? other = await ofOther.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(other);

        // The second tenant has the only place of the replica. The end of the first work gives no second one.
        first.Dispose();
        first.Dispose();
        Assert.False(ofBusy.IsCompleted);
        other.Dispose();
        using WorkPlace? next = await ofBusy.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(next);
        Assert.Null(await limiter.EnterAsync(_other, TimeSpan.Zero, Ct));
    }

    [Fact]
    public async Task BackgroundWork_HasASmallerLimit_AndTakesNoPlaceInTheQueueOfTheRequests()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 3, perReplica: 10, background: 1, queue: 1);
        WorkPlace poll = await limiter.EnterInBackgroundAsync(_busy, Ct);
        Task<WorkPlace>[] polls = [limiter.EnterInBackgroundAsync(_busy, Ct), limiter.EnterInBackgroundAsync(_busy, Ct)];

        using IDisposable first = await EnterAsync(limiter, _busy);
        using IDisposable second = await EnterAsync(limiter, _busy);
        Task<WorkPlace?> queued = limiter.EnterAsync(_busy, Long, Ct);
        Assert.Null(await limiter.EnterAsync(_busy, Long, Ct));
        Assert.All(polls, waiting => Assert.False(waiting.IsCompleted));
        Assert.False(queued.IsCompleted);

        // The polls came first, but only one can run. So the request gets its place next.
        poll.Dispose();
        using WorkPlace next = await polls[0].WaitAsync(StepClock.Patience, Ct);
        Assert.False(queued.IsCompleted);
        first.Dispose();
        using IDisposable? request = await queued.WaitAsync(StepClock.Patience, Ct);
        Assert.NotNull(request);
        Assert.False(polls[1].IsCompleted);
        next.Dispose();
        using IDisposable last = await polls[1].WaitAsync(StepClock.Patience, Ct);
    }

    [Fact]
    public async Task ARequest_WaitsOnlySomeTime()
    {
        StepClock clock = new();
        TenantWorkLimiter limiter = Limiter(perTenant: 1, perReplica: 1, clock: clock);
        IDisposable place = await EnterAsync(limiter, _busy);

        Task<WorkPlace?> waiting = limiter.EnterAsync(_busy, TimeSpan.FromSeconds(10), Ct);
        int[] waits = await clock.EndWaitsAsync(1);
        Assert.Equal([10], waits);
        Assert.Null(await waiting.WaitAsync(StepClock.Patience, Ct));
        Assert.Null(await limiter.EnterAsync(_busy, TimeSpan.Zero, Ct));

        // Nobody waits anymore, so the place is free for the next request.
        place.Dispose();
        using IDisposable next = await EnterAsync(limiter, _other);
    }

    [Fact]
    public async Task AClientThatGoesAway_LeavesTheQueue_AndAPlaceIsFreeOnlyOnce()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 1, perReplica: 1);
        IDisposable place = await EnterAsync(limiter, _busy);
        using CancellationTokenSource gone = new();
        Task<WorkPlace?> waiting = limiter.EnterAsync(_busy, Long, gone.Token);
        Task<WorkPlace> poll = limiter.EnterInBackgroundAsync(_other, gone.Token);

        await gone.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poll);
        place.Dispose();
        place.Dispose();
        using IDisposable next = await EnterAsync(limiter, _busy);
        Assert.Null(await limiter.EnterAsync(_other, TimeSpan.Zero, Ct));
    }

    /// <summary>Many tenants at the same time, where some do not wait to the end. No place is lost, and none is used twice.</summary>
    [Fact]
    public async Task UnderLoad_TheLimitsHold_AndEachPlaceComesBack()
    {
        TenantWorkLimiter limiter = Limiter(perTenant: 2, perReplica: 5, background: 1, queue: 1000);
        Guid[] tenants = [.. Enumerable.Range(0, 5).Select(_ => Guid.NewGuid())];
        int[] ofTenant = new int[tenants.Length];
        int active = 0;
        int most = 0;
        int mostOfATenant = 0;

        await Task.WhenAll(Enumerable.Range(0, 2000).Select(i => Task.Run(
            async () =>
            {
                int tenant = i % tenants.Length;
                using CancellationTokenSource gone = new(i % 7 == 0 ? TimeSpan.FromMilliseconds(i % 5) : Long);

                try
                {
                    using IDisposable? place = i % 3 == 0
                        ? await limiter.EnterInBackgroundAsync(tenants[tenant], gone.Token)
                        : await limiter.EnterAsync(tenants[tenant], i % 11 == 0 ? TimeSpan.FromMilliseconds(1) : Long, gone.Token);

                    if (place is null)
                    {
                        return;
                    }

                    InterlockedMax(ref most, Interlocked.Increment(ref active));
                    InterlockedMax(ref mostOfATenant, Interlocked.Increment(ref ofTenant[tenant]));
                    await Task.Yield();
                    _ = Interlocked.Decrement(ref ofTenant[tenant]);
                    _ = Interlocked.Decrement(ref active);
                }
                catch (OperationCanceledException)
                {
                    // This client went away.
                }
            },
            Ct))).WaitAsync(StepClock.Patience, Ct);

        Assert.InRange(most, 1, 5);
        Assert.InRange(mostOfATenant, 1, 2);
        List<IDisposable> places = [];

        foreach (Guid tenant in tenants)
        {
            places.Add(await EnterAsync(limiter, tenant));
        }

        Assert.Null(await limiter.EnterAsync(Guid.NewGuid(), TimeSpan.Zero, Ct));
        places.ForEach(place => place.Dispose());
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen = Volatile.Read(ref target);

        while (value > seen && Interlocked.CompareExchange(ref target, value, seen) is int now && now != seen)
        {
            seen = now;
        }
    }

    private static TenantWorkLimiter Limiter(int perTenant, int perReplica, int background = 1, int queue = 10, bool waitsForOwnWork = true, TimeProvider? clock = null) =>
        new(perTenant, perReplica, background, queue, waitsForOwnWork, clock ?? TimeProvider.System);

    private static async Task<IDisposable> EnterAsync(TenantWorkLimiter limiter, Guid tenant)
    {
        IDisposable? place = await limiter.EnterAsync(tenant, TimeSpan.Zero, Ct);

        return place ?? throw new InvalidOperationException("No place is free.");
    }
}
