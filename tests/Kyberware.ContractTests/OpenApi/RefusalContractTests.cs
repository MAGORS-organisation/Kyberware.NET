using System.Net;
using System.Text;

using Kyberware.Control.Identity;
using Kyberware.Crypto;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// What a client gets for a request that no handler answers: a wrong path, method, media type, parameter or body, or no
/// key. The host is the real one, in the environment <c>Development</c>, where the framework would throw for a bad
/// request.
/// </summary>
public sealed class RefusalContractTests(ControlApiFactory host) : IClassFixture<ControlApiFactory>
{
    private const string UnknownPath = "/api/v1/nothing";

    private readonly HttpClient _client = host.CreateClient();

    [Theory]
    [InlineData(UnknownPath)]
    [InlineData("/nothing")]
    [InlineData("/")]
    [InlineData("/api/v1/domains/not-a-uuid")]
    [InlineData("/api/v1/links/1/nothing")]
    [InlineData("/v1/nothing")]
    [InlineData("/v1/claim-codes")] // Until 1.0.0-a3. It is below /api/v1 now.
    public async Task AnUnknownPath_IsNotFound_AlsoWithoutAKey(string path)
    {
        using HttpResponseMessage response = await SendAsync("GET", path);

        JsonObject document = await RefusalAsync(response, HttpStatusCode.NotFound, ProblemCodes.NotFound);
        Assert.Equal("unknown_path", Text(document, "reason"));
    }

    [Theory]
    [InlineData("DELETE", "/api/v1/links", "GET, POST")]
    [InlineData("PUT", "/api/v1/tenants/me", "GET, PATCH")]
    [InlineData("GET", "/abuse-reports", "POST")]
    [InlineData("GET", "/v1/resolve", "POST")]
    [InlineData("GET", "/api/v1/links/1/simulate", "POST")]
    public async Task AWrongMethod_IsNotAllowed_AndTheAnswerHasTheCorrectOnes(string method, string path, string allowed)
    {
        using HttpResponseMessage response = await SendAsync(method, path);

        await RefusalAsync(response, HttpStatusCode.MethodNotAllowed, ProblemCodes.MethodNotAllowed);
        Assert.Equal(allowed, string.Join(", ", response.Content.Headers.Allow.Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("/api/v1/links", "text/plain")]
    [InlineData("/api/v1/links/bulk", "application/json")]
    [InlineData("/abuse-reports", "text/plain")]
    [InlineData("/v1/events", "text/plain")]
    public async Task AWrongMediaType_IsUnsupported(string path, string mediaType)
    {
        using HttpResponseMessage response = await SendAsync("POST", path, "{}", mediaType);

        await RefusalAsync(response, HttpStatusCode.UnsupportedMediaType, ProblemCodes.UnsupportedMediaType);
    }

    [Theory]
    [InlineData("/api/v1/links")]
    [InlineData("/api/v1/links?domainId=1&limit=0")] // Only a caller with a key learns what is wrong with its request.
    public async Task ARequestWithoutAKey_IsUnauthorized(string path)
    {
        using HttpResponseMessage response = await SendAsync("GET", path);

        await RefusalAsync(response, HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
    }

    [Theory]
    [InlineData("/api/v1/links", HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized)]
    [InlineData(UnknownPath, HttpStatusCode.NotFound, ProblemCodes.NotFound)]
    [InlineData("/v1/events", HttpStatusCode.MethodNotAllowed, ProblemCodes.MethodNotAllowed)]
    public async Task ABrowser_GetsTheSameDocument(string path, HttpStatusCode status, string type)
    {
        using HttpResponseMessage response = await SendAsync("GET", path, headers: ("Accept", "text/html"));

        await RefusalAsync(response, status, type);
    }

    [Fact]
    public async Task AnUnknownParameter_IsRefusedByItsName()
    {
        using HttpResponseMessage response = await SendAsync("GET", "/api/v1/auth/config?x=1");

        JsonObject document = await RefusalAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed);
        Assert.Equal("""{"x":["This route has no query parameters."]}""", document["errors"]?.ToJsonString());
    }

    [Theory]
    [InlineData("""{"url": 5, "reason": "spam"}""", "url", "The value does not have the correct type or form.")]
    [InlineData("""{"reason": "spam"}""", "url", "This member is required.")]
    [InlineData("""{"url": "https://go.example/a", "url": "https://go.example/b", "reason": "spam"}""", "url", "This member is in the body more than once.")]
    [InlineData("""{"url" """, "body", "The body is not valid JSON.")]
    [InlineData("null", "body", "The route needs a JSON object as the body.")]
    [InlineData("", "body", "The route needs a JSON object as the body.")]
    public async Task AnUnreadableBody_NamesTheMember(string body, string member, string sentence)
    {
        // The framework writes an error about a body only for a client that accepts JSON.
        foreach (string accept in (string[])["application/json", "text/html", "application/x-ndjson"])
        {
            using HttpResponseMessage response = await SendAsync("POST", "/abuse-reports", body, headers: ("Accept", accept));

            JsonObject document = await RefusalAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed);
            KeyValuePair<string, JsonNode?> error = Assert.Single(document["errors"] as JsonObject ?? []);
            Assert.Equal((accept, member), (accept, error.Key));
            Assert.Equal((accept, sentence), (accept, error.Value?[0]?.GetValue<string>()));
        }
    }

    [Fact]
    public async Task AnAbuseReport_CanHaveAMemberTooMany()
    {
        // The reason is wrong too. The answer is about the reason alone, so the control plane has read the report.
        using HttpResponseMessage response = await SendAsync(
            "POST",
            "/abuse-reports",
            """{"url": "https://go.example/a", "reason": "boring", "phone": "+421"}""");

        JsonObject document = await RefusalAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ValidationFailed);
        Assert.Equal(["reason"], (document["errors"] as JsonObject ?? []).Select(error => error.Key));
    }

    [Theory]
    [InlineData("/api/v1/domains")]
    [InlineData(UnknownPath)]
    public async Task ACliClientOfAnAlphaRelease_ReadsWhatToInstall(string path)
    {
        using HttpResponseMessage response = await SendAsync("GET", path, headers: ("User-Agent", "kyberware-cli/1.0.0-a3"));

        JsonObject document = await RefusalAsync(response, HttpStatusCode.BadRequest, ProblemCodes.ClientTooOld);
        Assert.Contains("1.0.0-b1", Text(document, "detail"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/v1/auth/config", HttpStatusCode.OK)]
    [InlineData("/api/v1/auth/config?x=1", HttpStatusCode.BadRequest)]
    [InlineData("/api/v1/links", HttpStatusCode.Unauthorized)]
    [InlineData(UnknownPath, HttpStatusCode.NotFound)]
    [InlineData("/api/v1/webhooks/deliveries/replay-dead", HttpStatusCode.MethodNotAllowed)]
    public async Task EachAnswerOfTheManagementApi_HasItsVersion(string path, HttpStatusCode status)
    {
        using HttpResponseMessage response = await SendAsync("GET", path);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(["1"], response.Headers.GetValues("Kyberware-Api-Version"));
        AssertSecurityHeaders(response);
    }

    [Theory]
    [InlineData("/livez")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/v1/events")]
    [InlineData("/nothing")]
    public async Task AnotherAnswer_HasNoVersionOfTheManagementApi(string path)
    {
        using HttpResponseMessage response = await SendAsync("GET", path);

        Assert.False(response.Headers.Contains("Kyberware-Api-Version"));
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task AnAnswerOfTheExceptionHandler_HasTheHeadersToo()
    {
        // The handler clears the headers that are set before. The control plane must look for a key with the correct
        // form, and the database of this host does not answer.
        string key = host.Services.GetRequiredService<ApiKeyHasher>().Create().Token;
        using HttpResponseMessage response = await SendAsync("GET", "/api/v1/links", headers: ("X-Api-Key", key));

        await RefusalAsync(response, HttpStatusCode.ServiceUnavailable, ProblemCodes.DependencyUnavailable);
        Assert.Equal(["1"], response.Headers.GetValues("Kyberware-Api-Version"));
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task ThePreflightOfAnSdkRoute_StillGetsItsAnswer()
    {
        // The refusal comes before the CORS answer. The routing selects the SDK route for a preflight, so it goes on.
        using HttpResponseMessage response = await SendAsync(
            "OPTIONS",
            "/v1/events",
            headers:
            [
                ("Origin", "https://shop.example"),
                ("Access-Control-Request-Method", "POST"),
                ("Access-Control-Request-Headers", "x-kyberware-sdk-key"),
            ]);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(["*"], response.Headers.GetValues("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task APageOfAnotherOrigin_CanReadHowLongItWaits()
    {
        // The database of this host does not answer, so the route sends the 503 of the OpenAPI document. A browser shows a
        // header of such an answer to the page only when Access-Control-Expose-Headers names it.
        string key = host.Services.GetRequiredService<KyberwareSdkKeyFactory>().Create().Token;
        using HttpResponseMessage response = await SendAsync(
            "POST",
            "/v1/events",
            """{"install_id": "page", "events": [{"type": "session"}]}""",
            headers: [("Origin", "https://shop.example"), ("X-Kyberware-Sdk-Key", key)]);

        await RefusalAsync(response, HttpStatusCode.ServiceUnavailable, ProblemCodes.DependencyUnavailable);
        Assert.Equal(["5"], response.Headers.GetValues("Retry-After"));
        Assert.Equal(["Retry-After"], response.Headers.GetValues("Access-Control-Expose-Headers"));
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Equal(["DENY"], response.Headers.GetValues("X-Frame-Options"));
        Assert.Equal(["no-referrer"], response.Headers.GetValues("Referrer-Policy"));
    }

    private async Task<HttpResponseMessage> SendAsync(
        string method,
        string path,
        string? body = null,
        string mediaType = "application/json",
        params (string Name, string Value)[] headers)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        foreach ((string name, string value) in headers)
        {
            request.Headers.Add(name, value);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, mediaType);
        }

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Checks the status and the problem document, and returns the document.</summary>
    private static async Task<JsonObject> RefusalAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(ProblemContractTests.ProblemMediaType, response.Content.Headers.ContentType?.MediaType);

        JsonObject document = JsonNode.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)) as JsonObject ?? [];

        Assert.Equal(type, Text(document, "type"));
        Assert.Equal((int)status, document["status"]?.GetValue<int>());
        Assert.NotNull(document["trace_id"]);
        Assert.Null(document["traceId"]);

        return document;
    }

    private static string? Text(JsonObject document, string member) => document[member]?.GetValue<string>();
}
