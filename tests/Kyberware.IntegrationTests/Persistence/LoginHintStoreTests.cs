using Kyberware.Domain.Entities;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Configuration;

using NSubstitute;

using StackExchange.Redis;

namespace Kyberware.IntegrationTests.Persistence;

/// <summary>Login hints are in PostgreSQL, and Valkey only saves a query.</summary>
public sealed class LoginHintStoreTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerTheory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(TaskCanceledException))]
    public async Task WhenTheClientGivesUpTheConnectionToValkey_AHintIsStoredAndFound(Type failure)
    {
        // The client closes a connection that does not answer, and its commands end with one of these.
        Exception givenUp = (Exception)Activator.CreateInstance(failure)!;
        IDatabase cache = Substitute.For<IDatabase>();
        _ = cache.HashGetAsync(default, Arg.Any<RedisValue[]>()).ReturnsForAnyArgs(Task.FromException<RedisValue[]>(givenUp));
        _ = cache.ScriptEvaluateAsync(string.Empty).ReturnsForAnyArgs(Task.FromException<RedisResult>(givenUp));
        IConnectionMultiplexer valkey = Substitute.For<IConnectionMultiplexer>();
        _ = valkey.IsConnected.Returns(true);
        _ = valkey.GetDatabase().ReturnsForAnyArgs(cache);

        DapperLoginHintStore store = new(Database.ControlSource, new FastPersistenceOptions(), valkey);
        Guid tenantId = await TestSeed.TenantAsync(Database, "login-hints", cancellationToken: Ct);
        byte[] loginKeyHash = [.. Enumerable.Repeat((byte)7, 32)];
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await store.RecordAsync(
            new ClickLoginHint
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                LoginKeyHash = loginKeyHash,
                ClickId = "ck_login_hint",
                LinkId = null,
                DeeplinkPath = "/vip",
                OccurredAt = now,
                ExpiresAt = now.AddHours(1),
            },
            Ct);
        ClickLoginHint? found = await store.FindLatestAsync(tenantId, loginKeyHash, now.AddHours(-1), now, Ct);

        Assert.Equal("/vip", found?.DeeplinkPath);
    }
}
