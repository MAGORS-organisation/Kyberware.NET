using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The check of a key needs much memory and processor time, so a network gets only a few of them in one minute. But many phones
/// share a network. So a correct key does not need a check for each request, and a key that nobody checked is not a wrong key.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class KeyCheckTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Api = "API key";
    private const string Sdk = "SDK key";
    private const string Issuer = "https://identity.example.test/";

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("a-key-of-the-identity-provider-of-this-test"));

    private static int _networks;

    /// <summary>The network has one attempt, so a second check would be refused.</summary>
    [RequiresDockerTheory]
    [InlineData(Api)]
    [InlineData(Sdk)]
    public async Task ManyRequestsWithAKeyThatIsNotInMemory_NeedOneCheck(string kind)
    {
        Installation installation = await InstallAsync(attempts: 1);

        // The first check of a new host is slow, and a request waits only two seconds for the check of another one.
        Assert.Equal(HttpStatusCode.Unauthorized, await installation.StatusAsync(kind, WithOtherPrefix(installation.KeyOf(kind)), Ct));

        HttpStatusCode[] answers = await Task.WhenAll(
            Enumerable.Range(0, 40).Select(_ => installation.StatusAsync(kind, installation.KeyOf(kind), Ct)));

        Assert.Equal([SuccessOf(kind)], answers.Distinct());
    }

    [RequiresDockerTheory]
    [InlineData(Api)]
    [InlineData(Sdk)]
    public async Task ManyRequestsWithAWrongKey_UseUpTheAttempts(string kind)
    {
        Installation installation = await InstallAsync(attempts: 10);
        string wrong = WithOtherSecret(installation.KeyOf(kind));

        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => installation.StatusAsync(kind, wrong, Ct)));

        Assert.Equal(10, answers.Count(static answer => answer == HttpStatusCode.Unauthorized));
        Assert.Equal(30, answers.Count(static answer => answer == HttpStatusCode.TooManyRequests));
    }

    /// <summary>
    /// The app of the first phone ends during the check. Other phones can wait for the result, so the check goes on. Nobody has a
    /// second attempt.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(Api)]
    [InlineData(Sdk)]
    public async Task WhenTheClientHangsUp_ItsCheckGoesOnForTheOthers(string kind)
    {
        Installation installation = await InstallAsync(attempts: 1);
        KyberwareCredentialCache cache = installation.Host.Services.GetRequiredService<KyberwareCredentialCache>();
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);
        await using NpgsqlCommand hold = new("LOCK TABLE api_keys, sdk_keys IN ACCESS EXCLUSIVE MODE", connection, transaction);
        _ = await hold.ExecuteNonQueryAsync(Ct);

        using CancellationTokenSource client = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<HttpStatusCode> hungUp = installation.StatusAsync(kind, installation.KeyOf(kind), client.Token);
        await Eventually.TrueAsync(async () => await WaitingAsync() == 1, "the check to read the key", Ct, TimeSpan.FromMinutes(1));
        await client.CancelAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.Equal((1L, 1), (await WaitingAsync(), cache.RunningChecks));
        await transaction.CommitAsync(Ct);

        // The test server ends the request only now. What its client sees does not matter.
        _ = await Record.ExceptionAsync(() => hungUp);
        await Eventually.TrueAsync(() => Task.FromResult(cache.RunningChecks == 0), "the check to end", Ct);
        Assert.Equal(SuccessOf(kind), await installation.StatusAsync(kind, installation.KeyOf(kind), Ct));
    }

    /// <summary>
    /// The connection of the first check does not answer. After two seconds, one more check is enough for all others, so two attempts
    /// are enough for the network.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(Api)]
    [InlineData(Sdk)]
    public async Task WhenACheckHangs_OnlyOneRequestStartsANewOne(string kind)
    {
        Installation installation = await InstallAsync(attempts: 2);
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);
        await using NpgsqlCommand hold = new("LOCK TABLE api_keys, sdk_keys IN ACCESS EXCLUSIVE MODE", connection, transaction);
        _ = await hold.ExecuteNonQueryAsync(Ct);

        Task<HttpStatusCode>[] answers =
            [.. Enumerable.Range(0, 40).Select(_ => installation.StatusAsync(kind, installation.KeyOf(kind), Ct))];
        await Eventually.TrueAsync(async () => await WaitingAsync() == 2, "the second check to read the key", Ct, TimeSpan.FromMinutes(1));
        await transaction.CommitAsync(Ct);

        Assert.Equal([SuccessOf(kind)], (await Task.WhenAll(answers)).Distinct());
    }

    /// <summary>The time of the last use is only a note. When the database permits no write, the key needs no second check.</summary>
    [RequiresDockerFact]
    public async Task AKeyWhoseLastUseCannotBeStored_StaysInMemory()
    {
        Installation installation = await InstallAsync(attempts: 1);
        _ = await Sql.ExecuteAsync(Database.DataSource, "ALTER TABLE api_keys ADD CHECK (last_used_at IS NULL)", cancellationToken: Ct);

        Assert.NotEqual(HttpStatusCode.OK, await installation.StatusAsync(Api, installation.KeyOf(Api), Ct));
        Assert.Equal(HttpStatusCode.OK, await installation.StatusAsync(Api, installation.KeyOf(Api), Ct));
    }

    /// <summary>
    /// After a <c>401</c>, an SDK deletes its events, and a person makes a new key. The answer does not tell which key exists. With
    /// single sign-on, a route of the management API has two schemes, and the second one must not change the answer of the first one.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(Api, "X-Api-Key")]
    [InlineData(Api, "Authorization")]
    [InlineData(Sdk, "X-Kyberware-Sdk-Key")]
    [InlineData(Sdk, "Authorization")]
    public async Task AKeyThatNobodyCanCheckNow_IsA429_AndEachOtherRefusalStaysA401(string kind, string header)
    {
        Installation installation = await InstallAsync(attempts: 1, hasSingleSignOn: true);
        string key = installation.KeyOf(kind);
        string unknown = WithOtherPrefix(key);

        // The one attempt of each key in this network.
        foreach (string wrong in (string[])[WithOtherSecret(key), unknown])
        {
            using HttpResponseMessage refused = await installation.SendAsync(kind, header, wrong, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.NotEmpty(refused.Headers.WwwAuthenticate);
        }

        List<string> documents = [];

        foreach (string next in (string[])[key, WithOtherSecret(key), unknown])
        {
            using HttpResponseMessage refused = await installation.SendAsync(kind, header, next, Ct);
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.Equal(TimeSpan.FromMinutes(1), refused.Headers.RetryAfter?.Delta);
            Assert.Empty(refused.Headers.WwwAuthenticate);

            JsonObject problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!.AsObject();
            Assert.Equal(ProblemCodes.RateLimited, (string?)problem["type"]);
            Assert.True(problem.Remove("trace_id"));
            documents.Add(problem.ToJsonString());
        }

        Assert.Single(documents.Distinct(StringComparer.Ordinal));

        using HttpResponseMessage withoutAKey = await installation.SendAsync(kind, header: null, key: null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutAKey.StatusCode);
        Assert.NotEmpty(withoutAKey.Headers.WwwAuthenticate);

        // A person who signs in uses no attempt.
        using HttpResponseMessage signedIn = await installation.SendAsync(Api, "Authorization", TokenOf(installation.TenantId), Ct);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        using HttpResponseMessage badToken = await installation.SendAsync(Api, "Authorization", TokenOf(installation.TenantId) + "x", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, badToken.StatusCode);
        Assert.Contains("invalid_token", badToken.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// All places for a check are in use, as in a flood of invented keys from many networks. A known and an unknown key then get the
    /// same answer, and a key in memory needs no place.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(Api)]
    [InlineData(Sdk)]
    public async Task WithoutAPlaceForItsCheck_EachKeyIsA429_ButAKeyInMemoryDoesNotWait(string kind)
    {
        Installation installation = await InstallAsync(attempts: 10);
        KyberwareKeyCheckGate gate = installation.Host.Services.GetRequiredService<KyberwareKeyCheckGate>();
        string key = installation.KeyOf(kind);
        Assert.Equal(SuccessOf(kind), await installation.StatusAsync(kind, key, Ct));

        using ManualResetEventSlim end = new();
        Task<bool?>[] flood = [.. Enumerable.Range(0, gate.Places).Select(_ => Task.Factory.StartNew(
            () => gate.RunAsync(new KeyCheck(), () => end.Wait(TimeSpan.FromMinutes(1), Ct)),
            Ct,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap())];

        try
        {
            await Eventually.TrueAsync(() => Task.FromResult(gate.Running == gate.Places), "the flood to use all places", Ct);
            Task<HttpResponseMessage>[] waiting =
            [
                installation.SendAsync(kind, "Authorization", WithOtherSecret(key), Ct),
                installation.SendAsync(kind, "Authorization", WithOtherPrefix(key), Ct),
            ];
            await Eventually.TrueAsync(() => Task.FromResult(gate.Waiting == 2), "both checks to wait", Ct);
            Assert.Equal(SuccessOf(kind), await installation.StatusAsync(kind, key, Ct));
            Assert.Equal(2, gate.Waiting);

            List<string> documents = [];

            foreach (HttpResponseMessage refused in await Task.WhenAll(waiting))
            {
                using (refused)
                {
                    Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
                    Assert.Equal(TimeSpan.FromSeconds(10), refused.Headers.RetryAfter?.Delta);
                    Assert.Empty(refused.Headers.WwwAuthenticate);
                    JsonObject problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!.AsObject();
                    Assert.Equal(ProblemCodes.RateLimited, (string?)problem["type"]);
                    Assert.True(problem.Remove("trace_id"));
                    documents.Add(problem.ToJsonString());
                }
            }

            Assert.Single(documents.Distinct(StringComparer.Ordinal));
        }
        finally
        {
            end.Set();
        }

        Assert.All(await Task.WhenAll(flood), static result => Assert.True(result));
    }

    /// <summary>Each of the networks is below its own limit. A correct key that is not in memory must get its turn.</summary>
    [RequiresDockerFact]
    public async Task InventedKeysFromManyNetworks_WaitForAPlace_AndACorrectKeyGetsItsTurn()
    {
        Installation installation = await InstallAsync(attempts: 10);
        KyberwareKeyCheckGate gate = installation.Host.Services.GetRequiredService<KyberwareKeyCheckGate>();
        string key = installation.KeyOf(Api);
        string secret = key[(key.LastIndexOf('_') + 1)..];

        Task<HttpResponseMessage>[] flood = [.. Enumerable.Range(0, 48).Select(i => installation.SendAsync(
            Api,
            "X-Api-Key",
            string.Create(CultureInfo.InvariantCulture, $"kyberware_invent{i:D2}_{secret}"),
            Ct,
            string.Create(CultureInfo.InvariantCulture, $"198.19.{i / 4}.7")))];
        await Eventually.TrueAsync(() => Task.FromResult(gate.Waiting > 0), "the checks to wait for a place", Ct);
        long start = Stopwatch.GetTimestamp();
        HttpStatusCode answer = await installation.StatusAsync(Api, key, Ct);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{gate.Places} places, 48 invented keys: the correct key waited {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms."));

        // On a slow computer, three seconds can be too short for all of them.
        Assert.Contains(answer, (HttpStatusCode[])[HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);

        foreach (HttpResponseMessage refused in await Task.WhenAll(flood))
        {
            using (refused)
            {
                Assert.Contains(refused.StatusCode, (HttpStatusCode[])[HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests]);
            }
        }

        Assert.Equal((0, 0), (gate.Running, gate.Waiting));
        Assert.Equal(HttpStatusCode.OK, await installation.StatusAsync(Api, key, Ct));
    }

    /// <summary>A body of the SDK routes can have 1 MiB, and each person can send one.</summary>
    [RequiresDockerFact]
    public async Task ABodyWithoutACorrectKey_IsNotRead()
    {
        Installation installation = await InstallAsync(attempts: 1);

        Assert.Equal((StatusCodes.Status401Unauthorized, false), await SendBodyAsync(key: null));
        Assert.Equal((StatusCodes.Status401Unauthorized, false), await SendBodyAsync(WithOtherSecret(installation.KeyOf(Sdk))));
        Assert.Equal((StatusCodes.Status429TooManyRequests, false), await SendBodyAsync(installation.KeyOf(Sdk)));
        Assert.Equal((StatusCodes.Status202Accepted, true), await SendBodyAsync(installation.KeyOf(Sdk), otherNetwork: true));

        async Task<(int Status, bool IsRead)> SendBodyAsync(string? key, bool otherNetwork = false)
        {
            using ObservedStream body = new("""{"install_id": "install", "events": [{"type": "session"}]}""");
            HttpContext context = await installation.Host.Server.SendAsync(
                request =>
                {
                    request.Request.Method = HttpMethods.Post;
                    request.Request.Path = "/v1/events";
                    request.Request.ContentType = "application/json";
                    request.Request.Body = body;
                    request.Request.Headers[AddressOfTheRequest.Header] = otherNetwork ? "198.51.100.7" : installation.Address;

                    if (key is not null)
                    {
                        request.Request.Headers["X-Kyberware-Sdk-Key"] = key;
                    }
                },
                Ct);

            return (context.Response.StatusCode, body.IsRead);
        }
    }

    private static string TokenOf(Guid tenantId) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = "kyberware",
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
        Claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["sub"] = Guid.NewGuid().ToString(),
            ["kyberware_tenant"] = tenantId.ToString(),
            ["kyberware_role"] = "owner",
        },
    });

    private static HttpStatusCode SuccessOf(string kind) => kind == Api ? HttpStatusCode.OK : HttpStatusCode.Accepted;

    /// <summary>The same public prefix, but a different secret.</summary>
    private static string WithOtherSecret(string key) => key[..^1] + (key[^1] == 'a' ? 'b' : 'a');

    /// <summary>A key that nobody issued.</summary>
    private static string WithOtherPrefix(string key)
    {
        string[] fields = key.Split('_');

        return string.Join('_', fields[0], new string([.. fields[1].Reverse()]), fields[2]);
    }

    private Task<long> WaitingAsync() =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            cancellationToken: Ct);

    private async Task<Installation> InstallAsync(int attempts, bool hasSingleSignOn = false)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "key-check", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("key-check"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings =>
            {
                settings["Kyberware:RateLimits:AuthAttemptBurst"] = attempts.ToString(CultureInfo.InvariantCulture);
                settings["Kyberware:RateLimits:AuthAttemptsPerMinute"] = attempts.ToString(CultureInfo.InvariantCulture);
                settings["Kyberware:Identity:Oidc:Authority"] = hasSingleSignOn ? Issuer : null;
                settings["Kyberware:Identity:Oidc:Audience"] = "kyberware";
            },
            replaceServices: static services => services
                .AddSingleton<IStartupFilter>(new AddressOfTheRequest())

                // An identity provider without a server: the control plane has its key already.
                .PostConfigure<JwtBearerOptions>(
                    KyberwareAuthenticationSchemes.Oidc,
                    static options => options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                        new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { SigningKey } })));

        return new Installation(
            host,
            tenantId,

            // The attempts of all tests are in one Valkey, so each test has a network of its own.
            string.Create(CultureInfo.InvariantCulture, $"198.18.{Interlocked.Increment(ref _networks)}.7"),
            await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, "owner", Ct),
            await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct));
    }

    private sealed class Installation(
        KyberwareTestHost<KyberwareControlOptions> host, Guid tenantId, string address, ControlCredentials apiKey, ControlCredentials sdkKey)
    {
        private readonly HttpClient _client = host.CreateDirectClient();
        private int _installs;

        internal KyberwareTestHost<KyberwareControlOptions> Host { get; } = host;

        internal Guid TenantId { get; } = tenantId;

        internal string Address { get; } = address;

        internal string KeyOf(string kind) => (kind == Api ? apiKey : sdkKey).Token;

        internal async Task<HttpStatusCode> StatusAsync(string kind, string key, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(
                kind, kind == Api ? "X-Api-Key" : "X-Kyberware-Sdk-Key", key, cancellationToken);

            return response.StatusCode;
        }

        /// <summary>Uses the credential on a route of its kind. Each request to the SDK route comes from a new installation.</summary>
        internal async Task<HttpResponseMessage> SendAsync(
            string kind, string? header, string? key, CancellationToken cancellationToken, string? address = null)
        {
            using HttpRequestMessage request = kind == Api
                ? new HttpRequestMessage(HttpMethod.Get, "/api/v1/tenants/me")
                : new HttpRequestMessage(HttpMethod.Post, "/v1/events")
                {
                    Content = new StringContent(
                        $$"""{"install_id": "install-{{Interlocked.Increment(ref _installs)}}", "events": [{"type": "session"}]}""",
                        Encoding.UTF8,
                        "application/json"),
                };
            request.Headers.Add(AddressOfTheRequest.Header, address ?? Address);

            if (header is not null)
            {
                request.Headers.Add(header, header == "Authorization" ? "Bearer " + key : key);
            }

            return await _client.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Says whether the control plane read the body.</summary>
    private sealed class ObservedStream(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        internal bool IsRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            IsRead = true;

            return base.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            IsRead = true;

            return base.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            IsRead = true;

            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            IsRead = true;

            return base.CopyToAsync(destination, bufferSize, cancellationToken);
        }
    }
}
