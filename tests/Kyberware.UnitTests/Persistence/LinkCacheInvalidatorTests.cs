using Kyberware.Persistence.Fast.Caching;

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

using StackExchange.Redis;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// How the control plane tells the edge nodes about a change (<see cref="LinkCacheInvalidator"/>). A message that is
/// not sent must not look like one that is, because the edge nodes then use the old values and nobody knows it.
/// </summary>
public sealed class LinkCacheInvalidatorTests : IAsyncDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddHybridCache().Services.BuildServiceProvider();
    private readonly IConnectionMultiplexer _valkey = Substitute.For<IConnectionMultiplexer>();
    private readonly ISubscriber _channel = Substitute.For<ISubscriber>();
    private readonly LinkCacheInvalidator _invalidator;

    public LinkCacheInvalidatorTests()
    {
        _ = _valkey.GetSubscriber().Returns(_channel);
        _invalidator = new LinkCacheInvalidator(_services.GetRequiredService<HybridCache>(), _valkey);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _valkey.DisposeAsync();
        await _services.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMessage_IsGivenToTheClient_WhichWaitsForAConnectionThatIsNotBackYet(bool connected)
    {
        _ = _valkey.IsConnected.Returns(connected);

        await _invalidator.InvalidateLinkAsync("go.example.com", "shop", Ct);

        _ = await _channel.Received(1).PublishAsync(
            RedisChannel.Literal(LinkCacheInvalidator.InvalidationChannel),
            """{"type":"link","host":"go.example.com","slug":"shop"}""");
    }

    [Fact]
    public async Task AMessageThatCannotBeSent_IsAFailureForTheCaller()
    {
        _ = _valkey.IsConnected.Returns(true);
        _ = _channel.PublishAsync(default, default).ReturnsForAnyArgs(
            Task.FromException<long>(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "No connection.")));

        _ = await Assert.ThrowsAsync<RedisConnectionException>(
            async () => await _invalidator.InvalidateLinkAsync("go.example.com", "shop", Ct));
        _ = await Assert.ThrowsAsync<RedisConnectionException>(
            async () => await _invalidator.InvalidateHostAsync("go.example.com", Ct));
        _ = await Assert.ThrowsAsync<RedisConnectionException>(
            async () => await _invalidator.InvalidateTenantAsync(Guid.CreateVersion7(), Ct));
    }
}
