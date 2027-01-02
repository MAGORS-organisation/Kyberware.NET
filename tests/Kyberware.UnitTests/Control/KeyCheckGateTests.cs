using System.Collections.Concurrent;
using System.Diagnostics;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Crypto;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The calculations for the check of a key need much memory and processor time. <see cref="KyberwareKeyCheckGate"/> limits them for
/// all networks together.
/// </summary>
public sealed class KeyCheckGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(5, 5)]
    [InlineData(64, 8)]
    public void ThePlacesComeFromTheProcessors(int processors, int places) =>
        Assert.Equal(places, KyberwareKeyCheckGate.PlacesFor(processors));

    /// <summary>
    /// Sixty invented keys at once, with the real cost of a check. A correct key comes last. On a slow computer, its first try can end
    /// without a check, but not the second one, because no invented key waits longer than it.
    /// </summary>
    [Fact]
    public async Task ManyInventedKeys_DoNotRunMoreCalculationsAtOnceThanPlaces()
    {
        using KyberwareKeyCheckGate gate = new(TimeProvider.System, NullLogger<KyberwareKeyCheckGate>.Instance);
        ApiKeyHasher hasher = new(new Argon2PasswordHasher(new Argon2Options()), Options.Create(new CryptoOptions()));
        ApiKeyCredential correct = hasher.Create();
        byte[] decoy = hasher.Create().Hash;
        int running = 0;
        ConcurrentBag<int> seen = [];

        bool Verify(string key, byte[] hash)
        {
            seen.Add(Interlocked.Increment(ref running));

            try
            {
                return ApiKeyHasher.Verify(key, hash);
            }
            finally
            {
                _ = Interlocked.Decrement(ref running);
            }
        }

        Task<bool?>[] invented = [.. Enumerable.Range(0, 60).Select(
            i => Task.Run(() => gate.RunAsync(new KeyCheck(), () => Verify($"kyberware_invented_{i}", decoy)), Ct))];
        await WaitUntilAsync(() => gate.Waiting > gate.Places);
        long start = Stopwatch.GetTimestamp();
        bool? accepted = null;
        int tries = 0;

        for (; accepted is null && tries < 2; tries++)
        {
            accepted = await gate.RunAsync(new KeyCheck(), () => Verify(correct.Token, correct.Hash));
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{gate.Places} places: the correct key waited {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms, with {tries} tries.");

        Assert.DoesNotContain(true, await Task.WhenAll(invented));
        Assert.True(accepted);
        Assert.InRange(seen.Max(), 1, gate.Places);
        Assert.Equal((0, 0), (gate.Running, gate.Waiting));
    }

    [Fact]
    public async Task ACheckWithoutAPlace_EndsAfterThreeSeconds_WithOneWarningForAllOfThem()
    {
        StepClock clock = new();
        CollectingLogger log = new();
        using KyberwareKeyCheckGate gate = new(clock, log);
        using ManualResetEventSlim end = new();
        Task<bool?>[] running = Occupy(gate, end);
        await WaitUntilAsync(() => gate.Running == gate.Places);

        Task<bool?>[] waiting = [.. Enumerable.Range(0, 3).Select(_ => gate.RunAsync(new KeyCheck(), MustNotRun))];
        Assert.Equal(3, gate.Waiting);
        Assert.All(await clock.EndWaitsAsync(3), static seconds => Assert.Equal(3, seconds));

        Assert.All(await Task.WhenAll(waiting), static result => Assert.Null(result));
        Assert.Equal(0, gate.Waiting);
        Assert.Equal([5908], log.Events);

        end.Set();
        Assert.All(await Task.WhenAll(running), static result => Assert.True(result));
        Assert.True(await gate.RunAsync(new KeyCheck(), static () => true));
    }

    [Fact]
    public async Task WhenTheQueueIsFull_TheNextCheckDoesNotWait()
    {
        using KyberwareKeyCheckGate gate = new(new StepClock(), NullLogger<KyberwareKeyCheckGate>.Instance);
        using ManualResetEventSlim end = new();
        Task<bool?>[] running = Occupy(gate, end);
        await WaitUntilAsync(() => gate.Running == gate.Places);
        Task<bool?>[] waiting =
            [.. Enumerable.Range(0, KyberwareKeyCheckGate.QueueLength).Select(_ => gate.RunAsync(new KeyCheck(), static () => true))];

        Task<bool?> next = gate.RunAsync(new KeyCheck(), MustNotRun);

        Assert.True(next.IsCompleted);
        Assert.Null(await next);
        end.Set();
        Assert.All(await Task.WhenAll([.. running, .. waiting]), static result => Assert.True(result));
    }

    /// <summary>
    /// Forty requests with one key take one place in the queue. It is free again when the last client hangs up, and not before.
    /// </summary>
    [Fact]
    public async Task RequestsWithTheSameKey_WaitInOnePlaceOfTheQueue_UntilTheLastClientHangsUp()
    {
        StepClock clock = new();
        using KyberwareKeyCheckGate gate = new(clock, NullLogger<KyberwareKeyCheckGate>.Instance);
        using KyberwareCredentialCache cache = CreateCache(clock);
        using ManualResetEventSlim end = new();
        Task<bool?>[] running = Occupy(gate, end);
        await WaitUntilAsync(() => gate.Running == gate.Places);
        CancellationTokenSource[] clients = [.. Enumerable.Range(0, 40).Select(static _ => new CancellationTokenSource())];
        Task[] requests = [.. clients.Select(client => RequestAsync(cache, gate, MustNotRun, client.Token))];
        Assert.Equal(1, gate.Waiting);

        foreach (CancellationTokenSource client in clients[..^1])
        {
            await client.CancelAsync();
        }

        await Task.WhenAll(requests[1..^1].Select(static request => Record.ExceptionAsync(() => request).AsTask()));
        Assert.Equal(1, gate.Waiting);
        await clients[^1].CancelAsync();
        await WaitUntilAsync(() => gate.Waiting == 0 && cache.RunningChecks == 0);

        end.Set();
        _ = await Task.WhenAll(running);
        Array.ForEach(clients, static client => client.Dispose());
    }

    /// <summary>This replica is too busy for the check, so each request that waited for it gets the same answer without a try of its own.</summary>
    [Fact]
    public async Task ACheckWithoutAPlace_IsTheAnswerForEachRequestWithThisKey()
    {
        StepClock clock = new();
        using KyberwareKeyCheckGate gate = new(clock, NullLogger<KyberwareKeyCheckGate>.Instance);
        using KyberwareCredentialCache cache = CreateCache(clock);
        using ManualResetEventSlim end = new();
        Task<bool?>[] running = Occupy(gate, end);
        await WaitUntilAsync(() => gate.Running == gate.Places);

        Task<KeyCheckResult<SdkKeyCandidate>>[] requests =
            [.. Enumerable.Range(0, 40).Select(_ => RequestAsync(cache, gate, MustNotRun, Ct))];
        Assert.Equal(3, Assert.Single(await clock.EndWaitsAsync(1)));

        Assert.All(await Task.WhenAll(requests), static result => Assert.Equal((null, true), (result.Candidate, result.IsBusy)));
        end.Set();
        _ = await Task.WhenAll(running);
    }

    /// <summary>
    /// The two seconds of a request can end in the calculation, directly after a long wait of its check in the queue. A second check
    /// would take one more place, and one more attempt of the network.
    /// </summary>
    [Fact]
    public async Task ACheckThatGotItsPlace_DoesNotHang()
    {
        StepClock clock = new();
        using KyberwareKeyCheckGate gate = new(clock, NullLogger<KyberwareKeyCheckGate>.Instance);
        using KyberwareCredentialCache cache = CreateCache(clock);
        using ManualResetEventSlim end = new();
        using ManualResetEventSlim calculated = new();
        SdkKeyCandidate key = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [], "active", DateTimeOffset.UtcNow);
        int calculations = 0;
        Task<bool?>[] running = Occupy(gate, end);
        await WaitUntilAsync(() => gate.Running == gate.Places);

        Task<KeyCheckResult<SdkKeyCandidate>>[] requests = [.. Enumerable.Range(0, 5).Select(number => cache.CheckOnceAsync<SdkKeyCandidate>(
            "sdk",
            "kybsdk_prefix_secret",
            async (check, token) =>
            {
                _ = await gate.RunAsync(
                    check,
                    () =>
                    {
                        _ = Interlocked.Increment(ref calculations);
                        return calculated.Wait(StepClock.Patience, Ct);
                    });
                return new KeyCheckResult<SdkKeyCandidate>(key);
            },
            Ct))];
        end.Set();
        _ = await Task.WhenAll(running);
        await WaitUntilAsync(() => Volatile.Read(ref calculations) == 1);

        // The longest wait in the queue, which is over, and the waits of the four other requests.
        Assert.Equal((int[])[3, 2, 2, 2, 2], await clock.EndWaitsAsync(5));
        await clock.WaitedForAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        Assert.Equal(1, Volatile.Read(ref calculations));
        calculated.Set();

        Assert.All(await Task.WhenAll(requests), result => Assert.Same(key, result.Candidate));
        Assert.Equal(1, calculations);
    }

    private static bool MustNotRun() => throw new InvalidOperationException("This check has no place.");

    private static async Task<KeyCheckResult<SdkKeyCandidate>> RequestAsync(
        KyberwareCredentialCache cache, KyberwareKeyCheckGate gate, Func<bool> calculation, CancellationToken client) =>
        await cache.CheckOnceAsync<SdkKeyCandidate>(
            "sdk",
            "kybsdk_prefix_secret",
            async (check, _) => new KeyCheckResult<SdkKeyCandidate>(
                Candidate: null, IsBusy: await gate.RunAsync(check, calculation) is null),
            client);

    /// <summary>Uses all places until the event.</summary>
    private static Task<bool?>[] Occupy(KyberwareKeyCheckGate gate, ManualResetEventSlim end) =>
    [
        .. Enumerable.Range(0, gate.Places).Select(_ => Task.Run(
            () => gate.RunAsync(
                new KeyCheck(),
                () =>
                {
                    end.Wait(Ct);
                    return true;
                }),
            Ct)),
    ];

    private static KyberwareCredentialCache CreateCache(TimeProvider clock) =>
        new(Options.Create(new KyberwareIdentityOptions { CredentialCacheSeconds = 60 }), clock);

    private static async Task WaitUntilAsync(Func<bool> isDone)
    {
        for (int i = 0; i < 3000 && !isDone(); i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), Ct);
        }

        Assert.True(isDone());
    }

    private sealed class CollectingLogger : ILogger<KyberwareKeyCheckGate>
    {
        internal List<int> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Events)
            {
                Events.Add(eventId.Id);
            }
        }
    }
}
