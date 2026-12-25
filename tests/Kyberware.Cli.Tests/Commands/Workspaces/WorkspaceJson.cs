using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

/// <summary>
/// The workspace answers of the fake server (<c>/api/v1/tenants</c>), the paths, the texts the tests share and
/// their assertions. The ids are UUID v7 as the server issues them: those of one minute share their first digits
/// and differ in their last 8, the short id.
/// </summary>
internal static partial class WorkspaceJson
{
    public const string TenantsPath = "/api/v1/tenants";

    public const string OwnPath = "/api/v1/tenants/me";

    public const string DomainsPath = "/api/v1/domains";

    /// <summary>The bootstrap workspace <c>default</c>.</summary>
    public const string DefaultId = "0193a7c2-5b1e-7c3d-9f00-1234567890ab";

    public const string AcmeId = "0193b114-8e2f-7a10-b3c4-4e7f0a31c9d2";

    public const string OldShopId = "0193b6a0-2c4d-7e5f-8a1b-3c5d7e9f1a2b";

    /// <summary>A deleted workspace.</summary>
    public const string ClosedId = "0193b6a0-2c4d-7e5f-8a1b-00000000c105";

    /// <summary>An id created in the same minute as <see cref="AcmeId"/>: the same first 8 digits, other last 8.</summary>
    public const string AcmeTwinId = "0193b114-8e2f-7a10-b3c4-4e7f11112222";

    /// <summary>A name with a right-to-left override and Spectre markup, as a hostile server could store it.</summary>
    public const string HostileName = "Acme ‮[red]Corp";

    /// <summary><see cref="HostileName"/> as the CLI shows it: the override as U+FFFD, the markup as plain text.</summary>
    public const string HostileNameShown = "Acme �[red]Corp";

    public const string ListHint = "  `kyberware workspaces list --all` shows the workspaces.";

    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    public const string OperatorTail =
        ": that needs an owner key with the tenants:write scope in the workspace that operates this Kyberware server.";

    /// <summary>The meaning of each consent mode as the detail block shows it.</summary>
    public const string OffMeaning = "clicks are counted without data about the visitor; installs and SDK events are still stored";

    public const string AggregateMeaning =
        "clicks are stored with country, device and a hash of the IP address; no install is matched to a click";

    public const string FullMeaning = "installs are matched to clicks for visitors who consent (deferred deep linking)";

    /// <summary>The path of one workspace.</summary>
    public static string TenantPath(string id) => TenantsPath + "/" + id;

    /// <summary>A workspace as the server answers it.</summary>
    public static JsonObject Workspace(
        string id,
        string slug,
        string name,
        string status = "active",
        string consentMode = "aggregate_only",
        string createdAt = "2026-12-01T09:12:00+00:00") =>
        new()
        {
            ["id"] = id,
            ["slug"] = slug,
            ["name"] = name,
            ["status"] = status,
            ["consent_mode"] = consentMode,
            ["created_at"] = createdAt,
        };

    /// <summary>The bootstrap workspace <c>default</c>, created 2026-11-30 10:00 UTC.</summary>
    public static JsonObject Default(string status = "active") =>
        Workspace(DefaultId, "default", "Default", status, createdAt: "2026-11-30T10:00:00+00:00");

    /// <summary>The workspace <c>acme</c>, created 2026-12-01 09:12 UTC.</summary>
    public static JsonObject Acme(string status = "active", string consentMode = "full", string name = "Acme Corp") =>
        Workspace(AcmeId, "acme", name, status, consentMode);

    /// <summary>The suspended workspace <c>old-shop</c>, created 2026-12-02 15:40 UTC.</summary>
    public static JsonObject OldShop() =>
        Workspace(OldShopId, "old-shop", "Old Shop", "suspended", "off", "2026-12-02T15:40:00+00:00");

    /// <summary>The deleted workspace <c>closed-shop</c>.</summary>
    public static JsonObject Closed() => Workspace(ClosedId, "closed-shop", "Closed Shop", "deleted", "off");

    /// <summary>The answer of a workspace list: <c>{"items":[…],"total":n}</c>.</summary>
    public static string List(params JsonObject[] workspaces) =>
        new JsonObject
        {
            ["items"] = new JsonArray(workspaces.Select(workspace => (JsonNode?)workspace).ToArray()),
            ["total"] = workspaces.Length,
        }.ToJsonString();

    /// <summary>
    /// Workspaces <c>w0001</c> to <c>w&lt;count&gt;</c> with ids of one minute, as the server lists them up to its
    /// cap of 500.
    /// </summary>
    public static JsonObject[] Many(int count) =>
        Enumerable.Range(1, count)
            .Select(index => Workspace(
                string.Create(CultureInfo.InvariantCulture, $"0193c000-0000-7000-8000-{index:x12}"),
                string.Create(CultureInfo.InvariantCulture, $"w{index:0000}"),
                string.Create(CultureInfo.InvariantCulture, $"Workspace {index}")))
            .ToArray();

    /// <summary>Answers every <c>GET /api/v1/tenants</c>, with or without <c>includeDeleted</c>.</summary>
    public static void AnswerList(CliHarness cli, params JsonObject[] workspaces) =>
        cli.Answer(HttpMethod.Get, TenantsPath, HttpStatusCode.OK, List(workspaces));

    /// <summary>
    /// Answers <c>GET /api/v1/tenants?includeDeleted=true</c> with one list and <c>GET /api/v1/tenants</c> with
    /// another, as the server does.
    /// </summary>
    public static void AnswerLists(CliHarness cli, JsonObject[] withDeleted, JsonObject[] withoutDeleted) =>
        cli.AnswerWith(
            HttpMethod.Get,
            TenantsPath,
            request => CliHarness.JsonResponse(
                HttpStatusCode.OK,
                IncludesDeleted(request.RequestUri!) ? List(withDeleted) : List(withoutDeleted)));

    /// <summary>Answers <c>GET /api/v1/tenants/me</c>.</summary>
    public static void AnswerOwn(CliHarness cli, JsonObject workspace) =>
        cli.Answer(HttpMethod.Get, OwnPath, HttpStatusCode.OK, workspace.ToJsonString());

    /// <summary>Answers <c>GET /api/v1/tenants/{id}</c>.</summary>
    public static void AnswerOne(CliHarness cli, JsonObject workspace) =>
        cli.Answer(HttpMethod.Get, TenantPath((string)workspace["id"]!), HttpStatusCode.OK, workspace.ToJsonString());

    /// <summary>Answers a method on a path with the 403 the server writes for a missing role, scope or operator rule.</summary>
    public static void Forbid(CliHarness cli, HttpMethod method, string path) =>
        cli.AnswerWith(method, path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>Answers a method on a path with a Kyberware problem document.</summary>
    public static void Problem(CliHarness cli, HttpMethod method, string path, HttpStatusCode status, string type, string? detail = null) =>
        cli.AnswerWith(method, path, _ => CliHarness.ProblemResponse(status, type, detail));

    /// <summary>Whether a request asked for the deleted workspaces too.</summary>
    public static bool IncludesDeleted(Uri uri) => uri.Query.Contains("includeDeleted=true", StringComparison.Ordinal);

    /// <summary>The <c>GET /api/v1/tenants</c> requests, with or without <c>includeDeleted</c>.</summary>
    public static List<CapturedRequest> ListRequests(CliHarness cli) => cli.RequestsTo(HttpMethod.Get, TenantsPath);

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The operator refusal of an action.</summary>
    public static string OperatorRefusal(string action) => "✗ This API key may not " + action + OperatorTail;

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

    /// <summary>Fails unless the body of a request equals the JSON given, member names and values alike.</summary>
    public static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(request.Body)), request.Body);
    }

    /// <summary>
    /// Fails when the output speaks of tenants: the names hints and access texts must give exactly
    /// (<c>KYBERWARE_INSTANCE_TENANT_ID</c>, <c>control.config.instanceTenantId</c>, <c>kyberware_tenant</c>,
    /// <c>tenants:read</c>, <c>tenants:write</c>) are removed first, then no "tenant" or "tenants" may be left.
    /// </summary>
    public static void AssertNoTenantWord(CliHarness cli)
    {
        foreach (string text in new[] { cli.Stdout, cli.Stderr })
        {
            string prose = text
                .Replace("KYBERWARE_INSTANCE_TENANT_ID", string.Empty, StringComparison.Ordinal)
                .Replace("control.config.instanceTenantId", string.Empty, StringComparison.Ordinal)
                .Replace("kyberware_tenant", string.Empty, StringComparison.Ordinal)
                .Replace("tenants:read", string.Empty, StringComparison.Ordinal)
                .Replace("tenants:write", string.Empty, StringComparison.Ordinal);
            Assert.False(TenantWord().IsMatch(prose), "The output speaks of tenants: " + prose);
        }
    }

    [GeneratedRegex(@"\btenants?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TenantWord();
}
