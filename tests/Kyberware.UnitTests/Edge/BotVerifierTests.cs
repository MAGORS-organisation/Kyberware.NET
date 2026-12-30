using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

using Kyberware.Edge.Clients;
using Kyberware.Edge.Configuration;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The owner of an address decides how long its reverse lookup takes, and the operating system cannot stop a lookup that has
/// started. So slow lookups must cost neither the visitor nor the other visitors anything.
/// </summary>
public sealed class BotVerifierTests : IDisposable
{
    private readonly BotDetectionOptions _options = new() { VerificationTimeoutMilliseconds = 100 };
    private readonly ManualResetEventSlim _answer = new();
    private readonly ConcurrentQueue<string> _asked = new();
    private readonly BotVerifier _verifier;

    public BotVerifierTests() => _verifier = new BotVerifier(
        Options.Create(_options),
        TimeProvider.System,
        NullLogger<BotVerifier>.Instance,
        address =>
        {
            _asked.Enqueue(address);
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            _answer.Wait();

            return address.StartsWith("66.", StringComparison.Ordinal) ? "crawl.googlebot.com" : "host.example.com";
        },
        static hostName => hostName == "crawl.googlebot.com" ? [IPAddress.Parse("66.249.66.1")] : throw new SocketException());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _answer.Set();
        SpinWait.SpinUntil(() => _verifier.RunningLookups == 0, TimeSpan.FromSeconds(10));
        _answer.Dispose();
    }

    [Theory]
    [InlineData("66.249.66.1", true)]
    [InlineData("66.249.66.2", false)]
    [InlineData("203.0.113.7", false)]
    public async Task AClaim_IsConfirmedByBothLookups_AndTheVerdictIsKept(string address, bool isGenuine)
    {
        _options.VerificationTimeoutMilliseconds = 30_000;
        _answer.Set();

        Assert.Equal(isGenuine, await AskAsync(address));
        Assert.Equal(isGenuine, await AskAsync(address));
        Assert.Single(_asked);
    }

    [Fact]
    public async Task ASlowLookup_HoldsTheVisitorOnlyForTheBudget_AndItsResultIsKept()
    {
        Assert.False(await AskAsync("66.249.66.1").WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(1, _verifier.RunningLookups);

        // Nobody remembers the answer of the budget: the crawler is confirmed as soon as its lookup has ended.
        _answer.Set();
        Assert.True(SpinWait.SpinUntil(() => _verifier.RunningLookups == 0, TimeSpan.FromSeconds(10)));
        Assert.True(await AskAsync("66.249.66.1"));
        Assert.Single(_asked);
    }

    [Fact]
    public async Task OneAddress_HasOneLookupAtMost()
    {
        _options.VerificationTimeoutMilliseconds = 30_000;
        Task<bool>[] visits = [.. Enumerable.Range(0, 50).Select(_ => AskAsync("66.249.66.1"))];
        bool other = await AskAsync("66.249.66.1", CrawlerCatalog.Bing);
        _answer.Set();

        Assert.All(await Task.WhenAll(visits), Assert.True);
        Assert.False(other);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task WithoutAFreePlace_AVisitorDoesNotWait_AndIsAskedAboutLater()
    {
        Task<bool>[] slow = [.. Enumerable.Range(1, BotVerifier.MaxLookups).Select(i => AskAsync($"203.0.113.{i}"))];

        for (int i = 0; i < 100; i++)
        {
            Task<bool> visit = AskAsync(i == 0 ? "66.249.66.1" : $"198.51.100.{i}");
            Assert.True(visit.IsCompletedSuccessfully);
            Assert.False(await visit);
        }

        // The visitors have their answers, but a place is free only when its lookup has ended.
        Assert.All(await Task.WhenAll(slow), Assert.False);
        Assert.Equal(BotVerifier.MaxLookups, _verifier.RunningLookups);
        Assert.False(await AskAsync("66.249.66.1"));

        _answer.Set();
        Assert.True(SpinWait.SpinUntil(() => _verifier.RunningLookups == 0, TimeSpan.FromSeconds(10)));
        Assert.True(await AskAsync("66.249.66.1"));
        Assert.Equal(BotVerifier.MaxLookups + 1, _asked.Count);
    }

    private Task<bool> AskAsync(string address, string crawler = CrawlerCatalog.Google) =>
        _verifier.IsGenuineAsync(crawler, IPAddress.Parse(address), Ct).AsTask();
}
