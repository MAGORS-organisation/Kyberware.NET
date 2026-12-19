using System.Reflection;
using System.Text;

using Kyberware.Control.Features.Shared;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// <c>Idempotency-Key</c> has to make a retried write safe and an accidentally reused key loud: the
/// same key with the same body replays the stored response, the same key with a different body is a
/// conflict rather than a second write.
/// </summary>
/// <remarks>
/// <para>
/// The decision is split across two pieces of production code — the filter derives the request hash
/// and the store compares it against what was recorded — and both are private static methods on
/// types whose public entry points need a database. The whole path through
/// <see cref="IdempotencyStore.BeginAsync"/> therefore belongs to the integration suite, which needs
/// a real Postgres for the unique index that makes the reservation atomic.
/// </para>
/// <para>
/// What can be decided without a database is the pair of functions that produce the answer, and they
/// are what is tested here: the hash the filter computes from a request, and the outcome the store
/// derives from a stored row and that hash. They are reached by reflection rather than being
/// re-implemented — a re-implementation would pass while the real code was wrong, which is the one
/// thing a test of this kind must not do.
/// </para>
/// </remarks>
public sealed class IdempotencyTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SameKeyAndSameBody_ReplaysTheStoredResponse()
    {
        byte[] hash = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");

        IdempotencyRecord stored = Stored(hash, status: 201, body: """{"id":"77"}""");

        IdempotencyLookup lookup = Evaluate(stored, hash, Now);

        Assert.Equal(IdempotencyOutcome.Replay, lookup.Outcome);
        Assert.Equal(201, lookup.ResponseStatus);
        Assert.Equal("""{"id":"77"}""", lookup.ResponseBody);
    }

    [Fact]
    public async Task SameKeyAndDifferentBody_IsAConflictRatherThanASecondWrite()
    {
        byte[] first = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");
        byte[] second = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"winter"}""");

        Assert.NotEqual(first, second);

        IdempotencyRecord stored = Stored(first, status: 201, body: """{"id":"77"}""");

        // Reusing one key for two requests is a client mistake, and replaying the first response
        // would hide it. The stored response is deliberately not returned.
        Assert.Equal(IdempotencyOutcome.Conflict, Evaluate(stored, second, Now).Outcome);
    }

    [Fact]
    public async Task SameKeyOnADifferentRoute_HashesDifferently()
    {
        byte[] links = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");
        byte[] bulk = await RequestHashAsync("POST /api/v1/links/bulk", "/api/v1/links/bulk", body: """{"slug":"summer"}""");

        Assert.NotEqual(links, bulk);
    }

    [Fact]
    public async Task SameKeyAndBodyWithADifferentQueryString_HashesDifferently()
    {
        byte[] plain = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"s"}""");

        byte[] withQuery = await RequestHashAsync(
            "POST /api/v1/links",
            "/api/v1/links",
            body: """{"slug":"s"}""",
            queryString: "?dry_run=true");

        Assert.NotEqual(plain, withQuery);
    }

    [Fact]
    public async Task TheSameRequestTwice_HashesIdentically()
    {
        byte[] first = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");
        byte[] second = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task ReadingTheBodyForTheHash_LeavesItReadableForTheHandler()
    {
        var context = Request("/api/v1/links", """{"slug":"summer"}""", queryString: null);

        _ = await ComputeHashAsync(context, "POST /api/v1/links");

        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        string body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        // The filter rewinds the buffered body; without that the endpoint would receive nothing.
        Assert.Equal("""{"slug":"summer"}""", body);
    }

    [Fact]
    public async Task AFirstAttemptStillRunning_IsRefusedRatherThanRunTwice()
    {
        byte[] hash = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");

        // Status zero is the reservation the filter writes before the handler runs.
        IdempotencyRecord reserved = Stored(hash, status: 0, body: null);

        Assert.Equal(IdempotencyOutcome.InProgress, Evaluate(reserved, hash, Now).Outcome);
    }

    [Fact]
    public async Task AnExpiredRecord_LetsTheRequestProceedAfresh()
    {
        byte[] hash = await RequestHashAsync("POST /api/v1/links", "/api/v1/links", body: """{"slug":"summer"}""");

        IdempotencyRecord stored = Stored(hash, status: 201, body: """{"id":"77"}""");
        stored.ExpiresAt = Now.AddSeconds(-1);

        // Past its retention the key is simply unknown again — including for a different body, which
        // is why the expiry test comes before the hash comparison.
        Assert.Equal(IdempotencyOutcome.Proceed, Evaluate(stored, hash, Now).Outcome);
    }

    [Fact]
    public void TheHashComparison_IsFixedTime()
    {
        MethodInfo evaluate = EvaluateMethod;

        // The stored hash is derived from a request body an attacker may control; comparing it with
        // an early exit would leak it byte by byte.
        Assert.True(
            Kyberware.UnitTests.Crypto.ConstantTimeAssertion.CallsFixedTimeEquals(typeof(IdempotencyStore), evaluate.Name),
            "IdempotencyStore.Evaluate must compare request hashes with CryptographicOperations.FixedTimeEquals.");
    }

    [Fact]
    public void HeaderName_IsTheDocumentedOne() =>
        Assert.Equal("Idempotency-Key", IdempotencyFilter.HeaderName);

    [Fact]
    public void CredentialReference_KeepsOnlyTheIdAndThePrefix()
    {
        // The credential sits under names a blocklist would miss as well as under "secret": only an
        // allowlist of what a retry needs keeps every one of them out of the store.
        const string response = """
            {
              "id": "0d6a1a8e-4c1c-4a51-9a59-3d5f0c2b7d11",
              "prefix": "AbCd1234",
              "secret": "kyberware_AbCd1234_TheOneTimeSecretPartXyz0123456789abcdefghij",
              "key": "kybsdk_AbCd1234_KeyUnderAnotherName",
              "token": "token-under-another-name",
              "nested": { "signing_secret": "nested-secret-value" },
              "name": "Reporting"
            }
            """;

        string? stored = IdempotencyFilter.CredentialReference(response);

        Assert.NotNull(stored);
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(stored);
        System.Text.Json.JsonElement root = document.RootElement;
        Assert.Equal(
            ["id", "prefix"],
            root.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("0d6a1a8e-4c1c-4a51-9a59-3d5f0c2b7d11", root.GetProperty("id").GetString());
        Assert.Equal("AbCd1234", root.GetProperty("prefix").GetString());
    }

    [Fact]
    public void CredentialReference_KeepsANumericId() =>
        Assert.Equal("""{"id":120179414817456128}""", IdempotencyFilter.CredentialReference("""{"id": 120179414817456128, "secret": "s"}"""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("kyberware_AbCd1234_not-json")]
    [InlineData("""["kyberware_AbCd1234_InAnArray"]""")]
    [InlineData("""{"secret": "shown-once-no-identifier"}""")]
    [InlineData("""{"id": {"secret": "nested"}, "prefix": ["x"]}""")]
    [InlineData("""{"id": "truncated", "secret": "kyberware_""")]
    public void CredentialReference_StoresNothingWhenItFindsNoPlainIdentifier(string? response) =>
        Assert.Null(IdempotencyFilter.CredentialReference(response));

    [Fact]
    public async Task BufferingMiddleware_KnownOversizedBody_Returns413WithoutCallingNext()
    {
        bool calledNext = false;
        var middleware = new IdempotencyBufferingMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().BuildServiceProvider(),
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/links";
        context.Request.Headers[IdempotencyFilter.HeaderName] = "idem-too-large";
        context.Request.ContentLength = (1024 * 1024) + 1;

        await middleware.InvokeAsync(context);

        Assert.False(calledNext);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
    }

    [Fact]
    public async Task BufferingMiddleware_ChunkedBodyExceedingLimit_EnforcesBufferingCap()
    {
        var middleware = new IdempotencyBufferingMiddleware(async ctx =>
        {
            using var reader = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(reader, ctx.RequestAborted);
        });

        byte[] oversized = new byte[(1024 * 1024) + 1];
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/links";
        context.Request.Headers[IdempotencyFilter.HeaderName] = "idem-chunked-too-large";
        context.Request.Body = new NonSeekableStream(oversized);

        await Assert.ThrowsAsync<IOException>(() => middleware.InvokeAsync(context));
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    private static IdempotencyRecord Stored(byte[] requestHash, int status, string? body) => new()
    {
        Key = "key-1",
        Endpoint = "POST /api/v1/links",
        RequestHash = requestHash,
        ResponseStatus = status,
        ResponseBody = body,
        CreatedAt = Now.AddMinutes(-1),
        ExpiresAt = Now.AddHours(24),
    };

    private static DefaultHttpContext Request(string path, string body, string? queryString)
    {
        var context = new DefaultHttpContext();

        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.Request.ContentType = "application/json";

        if (queryString is not null)
        {
            context.Request.QueryString = new QueryString(queryString);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(body);

        context.Request.Body = new MemoryStream(bytes, writable: false);
        context.Request.ContentLength = bytes.Length;

        return context;
    }

    private static async Task<byte[]> RequestHashAsync(
        string endpoint,
        string path,
        string body,
        string? queryString = null) =>
        await ComputeHashAsync(Request(path, body, queryString), endpoint);

    private static readonly MethodInfo ComputeRequestHashMethod =
        typeof(IdempotencyFilter).GetMethod(
            "ComputeRequestHashAsync",
            BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("IdempotencyFilter.ComputeRequestHashAsync no longer exists.");

    private static readonly MethodInfo EvaluateMethod =
        typeof(IdempotencyStore).GetMethod("Evaluate", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("IdempotencyStore.Evaluate no longer exists.");

    private static async Task<byte[]> ComputeHashAsync(HttpContext context, string endpoint) =>
        await (Task<byte[]>)ComputeRequestHashMethod.Invoke(null, [context, endpoint])!;

    private static IdempotencyLookup Evaluate(IdempotencyRecord record, byte[] requestHash, DateTimeOffset now) =>
        (IdempotencyLookup)EvaluateMethod.Invoke(null, [record, requestHash, now])!;
}
