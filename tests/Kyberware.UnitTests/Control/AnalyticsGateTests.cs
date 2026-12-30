using System.Net.ServerSentEvents;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Features.Analytics;
using Kyberware.Domain.Analytics;

using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>How the reports share the database connections with the rollup and the retention, and how a stream uses them.</summary>
public sealed class AnalyticsGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", 16, 12)]
    [InlineData(";Maximum Pool Size=100", 100, 12)]
    [InlineData(";MaxPoolSize=8", 8, 6)]
    [InlineData(";Maximum Pool Size=3", 3, 1)]
    [InlineData(";Maximum Pool Size=1", 3, 1)]
    public async Task TheReports_LeaveAConnectionForEachJob_AlsoInASmallPool(string setting, int connections, int reports)
    {
        await using NpgsqlAnalyticsConnectionFactory pool = new("Host=db.test;Username=kyberware" + setting, new FixedOptions());

        AnalyticsGate gate = new(TimeProvider.System, pool);

        Assert.Equal(connections, pool.MaxConnections);
        Assert.Equal(reports, gate.ReportsAtOnce);
        Assert.True(pool.MaxConnections - gate.ReportsAtOnce >= AnalyticsGate.ConnectionsOfTheJobs);
    }

    [Fact]
    public void WithoutAPool_TheReportsHaveTheirOwnLimit() =>
        Assert.Equal(AnalyticsGate.ReportsPerReplica, new AnalyticsGate(TimeProvider.System).ReportsAtOnce);

    [Fact]
    public async Task TheInterval_StartsAtTheEndOfAPoll()
    {
        StepClock clock = new();
        int polls = 0;
        TaskCompletionSource slow = new();
        using Lease lease = new();
        await using IAsyncEnumerator<SseItem<string>> events = StreamAnalytics
            .PollAsync(Query, follow: true, CountAsync, clock, TimeSpan.FromSeconds(7), lease, Ct)
            .GetAsyncEnumerator(Ct);

        // No timer runs while the query does.
        ValueTask<bool> first = events.MoveNextAsync();
        Assert.False(first.IsCompleted);
        Assert.False(clock.WaitedForAsync().IsCompleted);
        slow.SetResult();
        Assert.True(await first);

        ValueTask<bool> second = events.MoveNextAsync();
        Assert.Equal(1, polls);
        int[] waits = await clock.EndWaitsAsync(1);
        Assert.Equal([7], waits);
        Assert.True(await second);
        Assert.Equal(2, polls);

        async Task<FunnelSummary?> CountAsync(Func<AnalyticsQuery> next, CancellationToken cancellationToken)
        {
            polls++;
            await slow.Task.WaitAsync(cancellationToken);
            return new FunnelSummary(next().TenantId == Query.TenantId ? polls : 0, 0, 0, 0, 0m);
        }
    }

    [Fact]
    public async Task AStreamWhoseCredentialIsNotValidAnymore_Ends_AndGivesItsPlaceBack()
    {
        StepClock clock = new();
        using Lease lease = new();
        bool isValid = true;
        await using IAsyncEnumerator<SseItem<string>> events = StreamAnalytics
            .PollAsync(
                Query,
                follow: false,
                (_, _) => Task.FromResult(isValid ? new FunnelSummary(1, 0, 0, 0, 0m) : null),
                clock,
                TimeSpan.FromSeconds(2),
                lease,
                Ct)
            .GetAsyncEnumerator(Ct);
        Assert.True(await events.MoveNextAsync());

        isValid = false;
        ValueTask<bool> next = events.MoveNextAsync();
        _ = await clock.EndWaitsAsync(1);

        Assert.False(await next);
        Assert.Equal(1, lease.Ends);
    }

    private static AnalyticsQuery Query { get; } = new()
    {
        TenantId = Guid.Parse("0193a7c2-0000-7000-8000-00000000a001"),
        From = DateTimeOffset.UnixEpoch,
        To = DateTimeOffset.UnixEpoch.AddDays(1),
    };

    private sealed class Lease : IDisposable
    {
        public int Ends { get; private set; }

        public void Dispose() => Ends++;
    }

    private sealed class FixedOptions : IOptionsMonitor<AnalyticsOptions>
    {
        public AnalyticsOptions CurrentValue { get; } = new();

        public AnalyticsOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AnalyticsOptions, string?> listener) => null;
    }
}
