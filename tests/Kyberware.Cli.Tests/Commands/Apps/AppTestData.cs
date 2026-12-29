using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps;

/// <summary>Messages, answers and assertions the app command tests share.</summary>
internal static class AppTestData
{
    public const string ReadAppsError = "✗ This API key may not read apps: that needs a key with the apps:read scope.";

    public const string ChangeAppsError =
        "✗ This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.";

    public const string ReadDomainsError = "✗ This API key may not read domains: that needs a key with the domains:read scope.";

    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    private const string DomainFullDetail =
        "The domain go.example.com already has 100 applications, and a domain can have at most 100. Remove the domain from other "
        + "applications, or use a different domain.";

    /// <summary>What standard error has after <see cref="DomainFull"/>.</summary>
    public static readonly string[] DomainFullError =
    [
        "✗ A quota on the server was reached, so the request was refused.",
        "  " + DomainFullDetail,
        "  `kyberware apps edit <app> --remove-domain <host>` removes a domain from an app.",
    ];

    /// <summary>The app list of a workspace with an Android and an iOS app of the same bundle id, as the server orders it.</summary>
    public static JsonObject[] BothPlatforms() => [WorkspaceFixtures.AndroidAppObject(), WorkspaceFixtures.IosAppObject()];

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Answers a method on a path with the 403 the server writes for a missing role or scope.</summary>
    public static void Forbid(CliHarness cli, HttpMethod method, string path) =>
        cli.AnswerWith(method, path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>Answers <c>GET /api/v1/apps/{id}</c> with an app.</summary>
    public static void AnswerApp(CliHarness cli, JsonObject app, string id = WorkspaceFixtures.IosAppId) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.AppPath(id), HttpStatusCode.OK, app.ToJsonString());

    /// <summary>Fails unless a write carried an idempotency key of its own in the <c>D</c> format.</summary>
    public static void AssertFreshKey(CapturedRequest request) =>
        Assert.True(Guid.TryParseExact(request.Headers["Idempotency-Key"], "D", out _), "The write carries no idempotency key.");

    /// <summary>Fails unless every request was a read without an idempotency key.</summary>
    public static void AssertOnlyReads(CliHarness cli) =>
        Assert.All(cli.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.False(request.Headers.ContainsKey("Idempotency-Key"), "A read carries an idempotency key.");
        });

    /// <summary>Fails unless the body of a request equals the JSON given, ignoring member order.</summary>
    public static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(request.Body)), request.Body);
    }

    /// <summary>Fails unless standard error holds the access-denied message, its hint and, with <c>--verbose</c>, the refused request.</summary>
    public static void AssertRefused(CliHarness cli, string message, string? verboseRequest = null)
    {
        Assert.Equal(message, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(WhoamiHint, cli.StderrLines);
        if (verboseRequest is not null)
        {
            Assert.Contains(
                cli.StderrLines,
                line => line.StartsWith("  The server answered " + verboseRequest + " with HTTP 403", StringComparison.Ordinal));
        }
    }

    /// <summary>The answer to a request with a domain that has the most apps already.</summary>
    public static HttpResponseMessage DomainFull() =>
        CliHarness.ProblemResponse(HttpStatusCode.Conflict, "quota-exceeded", DomainFullDetail);

    /// <summary>The answer to a request with a domain that the workspace does not have.</summary>
    /// <param name="place">The place of the domain in <c>domain_ids</c>.</param>
    public static HttpResponseMessage UnknownDomain(int place) =>
        CliHarness.ProblemResponse(
            HttpStatusCode.BadRequest,
            "validation-failed",
            errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [string.Create(CultureInfo.InvariantCulture, $"domain_ids[{place}]")] = ["The domain does not exist."],
            });

    /// <summary>An answer of 200 with a fixture, for <see cref="CliHarness.AnswerWith"/>.</summary>
    public static Func<HttpRequestMessage, HttpResponseMessage> Returning(JsonObject app) =>
        _ => CliHarness.JsonResponse(HttpStatusCode.OK, app.ToJsonString());
}
