using System.Net.Sockets;

using Kyberware.Control.Features.Abuse;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Crypto;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kyberware.SecurityTests.Ssrf;

/// <summary>
/// What a tenant learns about a host that it names.
/// </summary>
/// <remarks>
/// The resolver of the control plane can know names that exist only in the network of the operator. A tenant gets the same
/// answer for a host that does not resolve and for a host without a permitted public address, and the operator finds the
/// reason in the log.
/// </remarks>
public sealed class HostAnswerTests : IDisposable
{
    private const string Private = "wiki.corp.example.com";
    private const string Mixed = "mixed.corp.example.com";
    private const string Unknown = "absent.corp.example.com";

    private readonly CapturingLoggerProvider _logs = new();
    private readonly AbuseMetrics _metrics = new(meterFactory: null);
    private readonly ServiceProvider _services;

    public HostAnswerTests()
    {
        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(_logs));
        services.AddSingleton<IHostAddressResolver, CorporateDns>();
        services.AddSingleton<ISigningKeyStore, NoStoredKeys>();
        services.Configure<CryptoOptions>(options => options.MasterSecret = "kyberware-security-tests-master-secret-000000000000000");
        services.AddKyberwareWebhooks(new ConfigurationBuilder().Build());
        _services = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _metrics.Dispose();
        _logs.Dispose();
    }

    [Theory]
    [InlineData(Private, "10.0.0.5")]
    [InlineData(Mixed, "93.184.216.34, 10.0.0.5")]
    [InlineData(Unknown, "HostNotFound")]
    public async Task AShortLinkAndAWebhook_GetOneAnswer_AndTheLogHasTheReason(string host, string reason)
    {
        PublicHostResolver hosts = _services.GetRequiredService<PublicHostResolver>();
        DefaultUrlSafetyChecker checker = new(
            [], hosts, _metrics, new FixedTimeProvider(), _services.GetRequiredService<ILogger<DefaultUrlSafetyChecker>>());

        UrlSafetyVerdict target = await checker.CheckAsync($"https://{host}/", TestContext.Current.CancellationToken);
        WebhookDestinationVerdict webhook = await WebhookDestinationPolicy.ValidateAsync(
            $"https://{host}/", allowPrivate: false, hosts, TestContext.Current.CancellationToken);

        Assert.Equal(UrlSafetyLevel.Blocked, target.Level);
        Assert.False(webhook.Accepted);
        Assert.Equal("The host does not resolve, or not all of its addresses are public.", target.Reason);
        Assert.Equal(target.Reason, webhook.Reason);
        Assert.Equal(
            2,
            _logs.Entries.Count(entry => entry.Message.Contains($"{host} is not a permitted destination", StringComparison.Ordinal)
                && entry.Message.Contains(reason, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ADelivery_ToAHostWithAPrivateAddress_EndsAsOneToAHostThatDoesNotResolve()
    {
        WebhookAttempt known = await SendAsync(Private);
        WebhookAttempt unknown = await SendAsync(Unknown);

        Assert.Equal(WebhookAttempt.Failed, known.Outcome);
        Assert.True(known.Retryable, "a failure of DNS can be short, so the delivery gets a later attempt");
        Assert.Equal(
            unknown with { Elapsed = default, Error = unknown.Error!.Replace(Unknown, Private, StringComparison.Ordinal) },
            known with { Elapsed = default });
        Assert.Contains(_logs.Entries, static entry => entry.Message.Contains("10.0.0.5", StringComparison.Ordinal));
        Assert.DoesNotContain("10.0.0.5", known.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressThatATenantWrites_HasARefusalOfItsOwn()
    {
        WebhookDestinationVerdict verdict = await WebhookDestinationPolicy.ValidateAsync(
            "https://10.0.0.5/", allowPrivate: false, _services.GetRequiredService<PublicHostResolver>(), TestContext.Current.CancellationToken);

        Assert.Contains("private", verdict.Reason, StringComparison.Ordinal);
    }

    private Task<WebhookAttempt> SendAsync(string host) =>
        _services.GetRequiredService<WebhookDispatcher>().SendAsync(
            Guid.CreateVersion7(),
            $"https://{host}/hook",
            _services.GetRequiredService<WebhookSecretProtector>().Protect(WebhookSecretProtector.NewSecret()),
            WebhookEventTypes.Test,
            "{}",
            TestContext.Current.CancellationToken);

    private sealed class CorporateDns : IHostAddressResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => host switch
        {
            Private => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.0.0.5")]),
            Mixed => Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5")]),
            _ => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)),
        };
    }

    private sealed class NoStoredKeys : ISigningKeyStore
    {
        public ValueTask<IReadOnlyList<SigningKeyMaterial>> LoadAsync(string purpose, CancellationToken ct) => new([]);

        public ValueTask SaveAsync(SigningKeyMaterial material, DateTimeOffset replacedNotAfter, CancellationToken ct) => default;

        public ValueTask RetireAsync(string kid, DateTimeOffset notAfter, CancellationToken ct) => default;
    }
}
