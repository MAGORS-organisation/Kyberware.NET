using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

using Kyberware.Domain.WellKnown;
using Kyberware.Edge.Telemetry;
using Kyberware.Edge.WellKnown;
using Kyberware.Persistence.Fast.Caching;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kyberware.SecurityTests.Hardening;

/// <summary>
/// The association files and the memory of an edge node. All tenants share this memory, each person can ask for the files, and an
/// administrator of one tenant decides how large they are.
/// </summary>
public sealed class AssociationFileMemoryTests
{
    /// <summary>The applications of a domain, and the fingerprints of each one: the most that the control plane permits.</summary>
    private const int MostApps = 100;
    private const int MostFingerprints = 200;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachAnswer_HasTheBytesOfTheFileItself_InPartsThatWaitForTheClient()
    {
        WellKnownDocument file = Store.Build(MostApps, MostFingerprints);
        Assert.InRange(file.Json.Length, 2_000_000, 2_500_000);

        Client first = await AnswerAsync(file);
        Client second = await AnswerAsync(file);

        Assert.Equal(file.Json, first.Text);
        Assert.All(first.Parts, part => Assert.InRange(part.Count, 1, 65_536));
        Assert.All(
            first.Parts.Zip(second.Parts),
            parts => Assert.Equal((parts.First.Array, parts.First.Offset), (parts.Second.Array, parts.Second.Offset)));

        static async Task<Client> AnswerAsync(WellKnownDocument file)
        {
            Client client = new();
            DefaultHttpContext context = new() { Response = { Body = client } };
            await new WellKnownJsonResult(file, maxAgeSeconds: 900).ExecuteAsync(context);
            Assert.Equal(file.Json.Length, context.Response.ContentLength);

            return client;
        }
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(MostApps, MostFingerprints, false)]
    public async Task AFile_IsBuiltOnce_AndOnlyANormalOneGoesToValkey(int apps, int fingerprints, bool isShared)
    {
        await using Node node = new(apps, fingerprints);
        string expected = Store.Build(apps, fingerprints).Json;

        string[] answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => node.GetAsync("one.example.test")));

        Assert.All(answers, answer => Assert.Equal(expected, answer));
        Assert.Equal(expected, await node.GetAsync("one.example.test"));
        Assert.Equal(1, node.Store.Builds);

        if (isShared)
        {
            _ = await node.Valkey.WaitForKeyAsync("one.example.test");
        }

        Assert.Equal(isShared ? 1 : 0, node.Valkey.Entries.Keys.Count(key => key.Contains("one.example.test", StringComparison.Ordinal)));
        Assert.DoesNotContain(node.Logs, entry => entry.Message.Contains("MaximumPayloadBytes", StringComparison.Ordinal));

        // The requests share one object. A copy for each of them would take the memory again.
        Assert.Same(await CachedAsync(), await CachedAsync());

        async Task<WellKnownDocument> CachedAsync() => await node.Services.GetRequiredService<HybridCache>().GetOrCreateAsync<WellKnownDocument>(
            LinkCacheKeys.AssetLinks("one.example.test"),
            static _ => throw new InvalidOperationException("The file is not in the memory of the node."),
            cancellationToken: Ct);
    }

    /// <summary>An edge node of 1.0.0-a3 can use the same Valkey during an upgrade.</summary>
    [Fact]
    public async Task TheEntryInValkey_StaysAsItWas()
    {
        await using Node node = new(apps: 1, fingerprints: 1);
        WellKnownDocument file = Store.Build(1, 1);
        string entry = $$"""{"json":"{{file.Json.Replace("\"", "\\u0022", StringComparison.Ordinal)}}","e_tag":"{{file.ETag.Replace("\"", "\\u0022", StringComparison.Ordinal)}}","content_type":"application/json"}""";

        _ = await node.GetAsync("one.example.test");
        string stored = Encoding.UTF8.GetString(node.Valkey.Entries[await node.Valkey.WaitForKeyAsync("one.example.test")]);
        Assert.Contains(entry, stored, StringComparison.Ordinal);

        // A second node reads this entry, and does not ask PostgreSQL.
        await using Node other = new(apps: 1, fingerprints: 1, node.Valkey);
        Assert.Equal(file.Json, await other.GetAsync("one.example.test"));
        Assert.Equal(0, other.Store.Builds);
    }

    [Fact]
    public async Task ManyLargeFiles_DoNotTakeTheMemoryOfTheNode()
    {
        await using Node node = new(MostApps, MostFingerprints);
        MemoryCacheOptions memory = node.Services.GetRequiredService<IOptions<MemoryCacheOptions>>().Value;
        Assert.InRange(memory.SizeLimit ?? 0, 1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4);

        // A node with place for four of these files.
        memory.SizeLimit = 4L * Store.Build(MostApps, MostFingerprints).Json.Length;

        for (int i = 0; i < 12; i++)
        {
            Assert.NotEmpty(await node.GetAsync($"{i}.example.test"));
            Assert.InRange(((MemoryCache)node.Services.GetRequiredService<IMemoryCache>()).Count, 1, 4);
        }
    }

    /// <summary>A build needs several times the memory of the file, and each connection to the database could do one.</summary>
    [Fact]
    public async Task ANode_BuildsOnlyFourFilesAtTheSameTime()
    {
        await using Node node = new(apps: 1, fingerprints: 1);

        string[] answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(number => node.GetAsync($"{number}.example.test")));

        Assert.All(answers, Assert.NotEmpty);
        Assert.Equal(40, node.Store.Builds);
        Assert.InRange(node.Store.MostAtOnce, 1, 4);
    }

    /// <summary>Each visitor can name hosts that nobody has. They must not take the places that the files of real domains need.</summary>
    [Fact]
    public async Task AHostThatNobodyHas_TakesNoPlace_AndIsSoonForgotten()
    {
        await using Node node = new(apps: 1, fingerprints: 1);
        Task<string>[] files = await TakeAllPlacesAsync(node);

        // A request that waits in vain for a place gets 503.
        Assert.Equal(HttpStatusCode.NotFound, await node.AskAsync("unknown.example.test"));
        Assert.Equal(files.Length, node.Store.Builds);

        node.Store.Hold!.SetResult();
        Assert.All(await Task.WhenAll(files), Assert.NotEmpty);
        Assert.Equal(
            TimeSpan.FromSeconds(node.Services.GetRequiredService<EdgeCacheOptions>().NegativeSeconds),
            node.Valkey.Lifetimes[await node.Valkey.WaitForKeyAsync("unknown.example.test")]);
        Assert.Equal(
            TimeSpan.FromMinutes(15),
            node.Valkey.Lifetimes[await node.Valkey.WaitForKeyAsync("0.example.test")]);
    }

    /// <summary>A file that the node cannot make is invisible from outside, so an operator can have an alert for this metric.</summary>
    [Fact]
    public async Task TheMetric_CountsADomain_UntilItsFileWorksAgain()
    {
        await using Node node = new(apps: 1, fingerprints: 1);
        DomainVerificationFailureRegistry failures = node.Services.GetRequiredService<DomainVerificationFailureRegistry>();

        // While PostgreSQL does not answer, the node does not know whether somebody has the host. Each visitor can invent one.
        node.Store.Failure = new InvalidOperationException("PostgreSQL does not answer.");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await node.AskAsync("unknown.example.test"));
        Assert.Equal(0, failures.Count);

        node.Store.Failure = null;
        node.Store.BuildFailure = new InvalidOperationException("An application has a wrong value.");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await node.AskAsync("broken.example.test"));
        Assert.Equal(1, failures.Count);

        // The domain has no iOS application.
        Assert.Equal(HttpStatusCode.NotFound, await node.AskAsync("broken.example.test", WellKnownPaths.AppleAppSiteAssociation));
        Assert.Equal(1, failures.Count);

        // Without a free place, the node does not try to make a file.
        node.Store.BuildFailure = null;
        Task<string>[] files = await TakeAllPlacesAsync(node);
        Assert.Equal(
            [HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable],
            await Task.WhenAll(node.AskAsync("broken.example.test"), node.AskAsync("other.example.test")));
        Assert.Equal(1, failures.Count);

        node.Store.Hold!.SetResult();
        Assert.All(await Task.WhenAll(files), Assert.NotEmpty);
        Assert.Equal(HttpStatusCode.OK, await node.AskAsync("broken.example.test"));
        Assert.Equal(0, failures.Count);
    }

    /// <summary>Asks for the files of four domains, and holds their builds until the test sets the result of the store.</summary>
    private static async Task<Task<string>[]> TakeAllPlacesAsync(Node node)
    {
        node.Store.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string>[] files = [.. Enumerable.Range(0, 4).Select(number => node.GetAsync($"{number}.example.test"))];

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));

        while (node.Store.Now < files.Length)
        {
            await Task.Delay(5, limit.Token);
        }

        return files;
    }

    /// <summary>With a limit, the memory of the node accepts only an entry that has a size.</summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(MostApps, MostFingerprints)]
    public async Task AFile_IsBuiltOnce_AlsoWithoutValkey(int apps, int fingerprints)
    {
        await using Node node = new(apps, fingerprints, hasValkey: false);

        Assert.Equal(await node.GetAsync("one.example.test"), await node.GetAsync("one.example.test"));
        Assert.Equal(HttpStatusCode.NotFound, await node.AskAsync("unknown.example.test"));
        Assert.Equal(1, node.Store.Builds);
    }

    /// <summary>The body of an answer. It keeps the memory that it gets, as the server does until the client reads it.</summary>
    private sealed class Client : MemoryStream
    {
        internal List<ArraySegment<byte>> Parts { get; } = [];

        internal string Text => string.Concat(Parts.Select(part => Encoding.UTF8.GetString(part)));

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.True(MemoryMarshal.TryGetArray(buffer, out ArraySegment<byte> part));
            int before = Parts.Count;
            await Task.Yield();
            Assert.Equal(before, Parts.Count);
            Parts.Add(part);
        }
    }

    /// <summary>An edge node without PostgreSQL.</summary>
    private sealed class Node : IAsyncDisposable
    {
        private readonly EdgeApiFactory _factory = new();
        private readonly WebApplicationFactory<Kyberware.Edge.Configuration.EdgeOptions> _node;

        internal Node(int apps, int fingerprints, SharedCache? valkey = null, bool hasValkey = true)
        {
            Store = new Store(apps, fingerprints);
            Valkey = valkey ?? new SharedCache();
            _node = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                _ = services.AddSingleton<IDomainConfigStore>(Store);

                if (hasValkey)
                {
                    _ = services.AddSingleton<IDistributedCache>(Valkey);
                }
            }));
        }

        internal Store Store { get; }

        internal SharedCache Valkey { get; }

        internal IServiceProvider Services => _node.Services;

        internal IEnumerable<CapturedLog> Logs => _factory.Logs.Entries;

        internal async Task<HttpStatusCode> AskAsync(string host, string path = WellKnownPaths.AssetLinks)
        {
            using HttpClient client = _node.CreateClient();
            using HttpResponseMessage response = await client.GetAsync(new Uri($"http://{host}{path}"), Ct);

            return response.StatusCode;
        }

        internal async Task<string> GetAsync(string host)
        {
            using HttpClient client = _node.CreateClient();
            using HttpResponseMessage response = await client.GetAsync(new Uri($"http://{host}{WellKnownPaths.AssetLinks}"), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return await response.Content.ReadAsStringAsync(Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await _node.DisposeAsync();
            await _factory.DisposeAsync();
        }
    }

    /// <summary>Gives each host the same Android applications, but nobody has the host <c>unknown.example.test</c>.</summary>
    private sealed class Store(int apps, int fingerprints) : IDomainConfigStore
    {
        private readonly Lock _gate = new();

        internal int Builds { get; private set; }

        internal int Now { get; private set; }

        internal int MostAtOnce { get; private set; }

        /// <summary>Each build waits for it.</summary>
        internal TaskCompletionSource? Hold { get; set; }

        /// <summary>What the database answers in place of a domain.</summary>
        internal Exception? Failure { get; set; }

        /// <summary>What a build ends with.</summary>
        internal Exception? BuildFailure { get; set; }

        internal static WellKnownDocument Build(int apps, int fingerprints) => WellKnownBuilder.BuildAssetLinks(
        [
            .. Enumerable.Range(0, apps).Select(app => new AndroidAppEntry
            {
                PackageName = $"com.example.app{app}",
                Sha256CertFingerprints =
                    [.. Enumerable.Range(0, fingerprints).Select(number => (((long)app * fingerprints) + number).ToString("X64", CultureInfo.InvariantCulture))],
                DynamicComponents = WellKnownBuilder.DefaultComponents,
            }),
        ])!;

        public async ValueTask<WellKnownDocument?> BuildAssetLinksAsync(string host, CancellationToken ct)
        {
            if (BuildFailure is not null)
            {
                throw BuildFailure;
            }

            lock (_gate)
            {
                Builds++;
                MostAtOnce = Math.Max(MostAtOnce, ++Now);
            }

            await Task.Delay(20, ct);
            await (Hold?.Task ?? Task.CompletedTask).WaitAsync(ct);

            lock (_gate)
            {
                Now--;
            }

            return host == "unknown.example.test" ? null : Build(apps, fingerprints);
        }

        public ValueTask<WellKnownDocument?> BuildAasaAsync(string host, CancellationToken ct) => new((WellKnownDocument?)null);

        public ValueTask<DomainRuntimeConfig?> GetDomainAsync(string host, CancellationToken ct)
        {
            DomainRuntimeConfig domain = new()
            {
                Id = Guid.Empty,
                TenantId = Guid.Empty,
                Host = host,
                TenantConsentMode = ConsentMode.Off,
                IsActive = true,
            };

            return Failure is not null
                ? ValueTask.FromException<DomainRuntimeConfig?>(Failure)
                : new(host == "unknown.example.test" ? null : domain);
        }
    }

    /// <summary>The cache that the edge nodes share.</summary>
    private sealed class SharedCache : IDistributedCache
    {
        internal ConcurrentDictionary<string, byte[]> Entries { get; } = new(StringComparer.Ordinal);

        internal ConcurrentDictionary<string, TimeSpan?> Lifetimes { get; } = new(StringComparer.Ordinal);

        /// <summary>Gives the key of the only entry for a host. The node stores an entry after its answer, so the entry can come later.</summary>
        internal async Task<string> WaitForKeyAsync(string host)
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(TimeSpan.FromSeconds(60));

            while (!Entries.Keys.Any(key => key.Contains(host, StringComparison.Ordinal)))
            {
                await Task.Delay(5, limit.Token);
            }

            return Entries.Keys.Single(key => key.Contains(host, StringComparison.Ordinal));
        }

        public byte[]? Get(string key) => Entries.GetValueOrDefault(key);

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));

        public void Refresh(string key)
        {
        }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key) => Entries.TryRemove(key, out _);

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);

            return Task.CompletedTask;
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            // A test waits for the entry, so the entry comes last.
            Lifetimes[key] = options.AbsoluteExpirationRelativeToNow;
            Entries[key] = value;
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);

            return Task.CompletedTask;
        }
    }
}
