using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Abuse;

/// <summary>
/// Answers, ids and texts of the abuse and privacy tests. Report ids are UUID v7 as <c>Guid.CreateVersion7</c> lays
/// them out: the first 8 hex digits are the top of a millisecond time, shared by reports filed within about a
/// minute (<c>01a22be6</c> here), and the last 8 are random, so the short ids differ.
/// </summary>
internal static class AbuseFixtures
{
    public const string ReportsPath = "/api/v1/abuse-reports";

    public const string QueuePath = "/api/v1/admin/abuse-reports";

    public const string TenantsPath = "/api/v1/tenants";

    public const string OwnTenantPath = "/api/v1/tenants/me";

    public const string LinkId = LinkFixtures.LinkId;

    public const string OtherLinkId = LinkFixtures.OtherLinkId;

    public const string QuarantinePath = "/api/v1/admin/links/" + LinkId + "/quarantine";

    public const string ReleasePath = QuarantinePath + "/release";

    /// <summary>A confirmed phishing report, 2026-11-30 10:00:41 UTC; short id <see cref="ShortA"/>.</summary>
    public const string ReportA = "01a22be6-4528-7c1d-9e42-6b0f3a2c1d57";

    public const string ShortA = "3a2c1d57";

    /// <summary>A new phishing report against the same link 11 seconds later, sharing the first 8 digits of <see cref="ReportA"/>.</summary>
    public const string ReportB = "01a22be6-7020-7a83-b5d0-2e9c7f4b8a06";

    public const string ShortB = "7f4b8a06";

    /// <summary>A new spam report against <see cref="OtherLinkId"/>, 2026-12-01 08:12:30 UTC.</summary>
    public const string ReportC = "01a230a9-95b0-7f12-8a6e-d43c5e0b9c21";

    public const string ShortC = "5e0b9c21";

    public const string TriagedId = "01a22be6-9c30-7d41-8e52-1a2b3c4d5e6f";

    public const string ConfirmedId = "01a22be6-a440-7e52-9f63-2b3c4d5e6f70";

    public const string RejectedId = "01a22be6-b550-7f63-a074-3c4d5e6f7081";

    public const string ResolvedId = "01a22be6-c660-7074-b185-4d5e6f708192";

    /// <summary>Two reports whose ids share the tail <see cref="CoffeeTail"/>, for the ambiguous short form.</summary>
    public const string CoffeeOne = "01a22be6-8a11-7b20-a3f4-51d2c0ffee00";

    public const string CoffeeTwo = "01a230a9-a2c4-7e05-9b18-0e47c0ffee00";

    public const string CoffeeTail = "c0ffee00";

    /// <summary>The workspace <c>acme</c>, which owns the fixture links.</summary>
    public const string AcmeId = LinkFixtures.TenantId;

    public const string AcmeShort = "567890ab";

    /// <summary>The workspace <c>default</c>.</summary>
    public const string DefaultWorkspaceId = "0193a7c1-9e2d-7a10-8b44-5c6d7e8f9012";

    /// <summary>The reporter's text of <see cref="ReportA"/>: two lines.</summary>
    public const string DetailsA = "The page asks for my bank password and\nthen sends it to a server abroad.";

    public const string ExcerptA = "The page asks for my bank password and…";

    public const string DetailsB = "Same link, same fake bank login.";

    public const string Hyperlink = "=HYPERLINK(\"https://evil.example/\",\"Click\")";

    public const string InstallId = "3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13";

    public const string ErasePath = "/api/v1/privacy/installs/" + InstallId;

    public const string ValidationFailedSentence = "✗ The server rejected the request because some values are not valid.";

    public const string CorrectHint = "  Correct the listed values and run the command again.";

    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    /// <summary>The path of a decision on a report.</summary>
    public static string DecisionPath(string reportId) => QueuePath + "/" + reportId + "/decision";

    /// <summary>A report as the server writes it; absent members are left out, as the server leaves out nulls.</summary>
    public static JsonObject Report(
        string id = ReportA,
        string status = "new",
        string reason = "phishing",
        string createdAt = "2026-11-30T10:00:41+00:00",
        string linkId = LinkId,
        string tenantId = AcmeId,
        string? details = null,
        string? resolutionNote = null,
        string? resolvedAt = null,
        bool hasContact = false)
    {
        JsonObject report = new()
        {
            ["id"] = id,
            ["tenant_id"] = tenantId,
            ["link_id"] = linkId,
            ["reason"] = reason,
            ["status"] = status,
            ["has_reporter_contact"] = hasContact,
            ["created_at"] = createdAt,
        };
        if (details is not null)
        {
            report["details"] = details;
        }

        if (resolvedAt is not null)
        {
            report["resolved_at"] = resolvedAt;
        }

        if (resolutionNote is not null)
        {
            report["resolution_note"] = resolutionNote;
        }

        return report;
    }

    /// <summary><see cref="ReportA"/>: confirmed, phishing, two lines of details, against <see cref="LinkId"/>.</summary>
    public static JsonObject A(string status = "confirmed", string? note = null) =>
        Report(ReportA, status, details: DetailsA, resolutionNote: note, hasContact: true);

    /// <summary><see cref="ReportB"/>: new, phishing, against <see cref="LinkId"/>.</summary>
    public static JsonObject B(string status = "new") =>
        Report(ReportB, status, createdAt: "2026-11-30T10:00:52+00:00", details: DetailsB);

    /// <summary><see cref="ReportC"/>: new, spam, against <see cref="OtherLinkId"/>, without details.</summary>
    public static JsonObject C(string status = "new") =>
        Report(ReportC, status, reason: "spam", createdAt: "2026-12-01T08:12:30+00:00", linkId: OtherLinkId);

    /// <summary>A report read the way the client reads it.</summary>
    public static AbuseReportDetailResponse Read(JsonObject report) =>
        JsonSerializer.Deserialize<AbuseReportDetailResponse>(report.ToJsonString(), KyberwareJson.Default)!;

    /// <summary>
    /// A full page of <paramref name="count"/> reports of one status, none of whose ids ends with a fixture's short
    /// id; <paramref name="seed"/> keeps the ids of two pages apart.
    /// </summary>
    public static JsonObject[] FullPage(string status, int seed, int count = 200, string linkId = OtherLinkId) =>
        Enumerable.Range(1, count)
            .Select(index => Report(
                string.Create(CultureInfo.InvariantCulture, $"01a22be6-{seed:x4}-7{index:x3}-8{index:x3}-{seed:x4}{index:x8}"),
                status,
                reason: "spam",
                createdAt: "2026-11-01T00:00:00+00:00",
                linkId: linkId))
            .ToArray();

    /// <summary>A page of a report list.</summary>
    public static string Page(params JsonObject[] reports) =>
        new JsonObject
        {
            ["items"] = new JsonArray(reports.Select(report => (JsonNode?)report.DeepClone()).ToArray()),
            ["total"] = reports.Length,
        }.ToJsonString();

    /// <summary>
    /// Answers a report list by its <c>status</c> query: the reports of that status from <paramref name="byStatus"/>,
    /// or an empty page. The harness matches the path only, so the responder branches on the query.
    /// </summary>
    public static void AnswerReports(CliHarness cli, string path, Dictionary<string, JsonObject[]> byStatus) =>
        cli.AnswerWith(
            HttpMethod.Get,
            path,
            request => CliHarness.JsonResponse(
                HttpStatusCode.OK,
                Page(byStatus.TryGetValue(QueryValue(request.RequestUri!, "status") ?? string.Empty, out JsonObject[]? reports) ? reports : [])));

    /// <summary>Answers a report list with the reports given, each under its own status.</summary>
    public static void AnswerReports(CliHarness cli, string path, params JsonObject[] reports) =>
        AnswerReports(
            cli,
            path,
            reports.GroupBy(report => report["status"]!.GetValue<string>()).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal));

    /// <summary>A workspace of the list.</summary>
    public static JsonObject Workspace(string id, string slug, string name, string status = "active") =>
        new()
        {
            ["id"] = id,
            ["slug"] = slug,
            ["name"] = name,
            ["status"] = status,
            ["consent_mode"] = "aggregate_only",
            ["created_at"] = "2026-11-01T10:00:00+00:00",
        };

    /// <summary>Answers <c>GET /api/v1/tenants</c> with <c>default</c> and <c>acme</c>.</summary>
    public static void AnswerWorkspaces(CliHarness cli) =>
        cli.Answer(
            HttpMethod.Get,
            TenantsPath,
            HttpStatusCode.OK,
            new JsonObject
            {
                ["items"] = new JsonArray(Workspace(DefaultWorkspaceId, "default", "Default"), Workspace(AcmeId, "acme", "Acme Corp")),
                ["total"] = 2,
            }.ToJsonString());

    /// <summary>Answers the lookup of a link with the fixture link, quarantined or not.</summary>
    public static void AnswerLink(CliHarness cli, string id = LinkId, string slug = LinkFixtures.Slug, bool quarantined = false)
    {
        JsonObject link = LinkFixtures.LinkObject(slug, id);
        if (quarantined)
        {
            link["quarantined_at"] = "2026-11-30T12:00:00+00:00";
        }

        cli.Answer(HttpMethod.Get, "/api/v1/links/" + id, HttpStatusCode.OK, link.ToJsonString());
    }

    /// <summary>The answer of an erasure.</summary>
    public static string Erasure(int installs, int attributions, int sdkEvents) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"erased_installs":{{installs}},"erased_attributions":{{attributions}},"erased_sdk_events":{{sdkEvents}}}""");

    /// <summary>The 400 problem document the server writes for a validation failure.</summary>
    public static HttpResponseMessage Invalid(string detail, string? field = null, string? message = null) =>
        CliHarness.ProblemResponse(
            HttpStatusCode.BadRequest,
            "validation-failed",
            detail,
            field is null ? null : new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message!] });

    /// <summary>The 400 of both report lists for an unknown status.</summary>
    public static HttpResponseMessage UnknownStatus() =>
        Invalid("The status filter is not a known report status.", "status", "Known statuses: new, triaged, confirmed, rejected, resolved.");

    /// <summary>A 429 with a short <c>Retry-After</c>, which the client waits out without a notice.</summary>
    public static HttpResponseMessage RateLimited() =>
        CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2));

    /// <summary>The framework document of a refused or unknown request.</summary>
    public static HttpResponseMessage Status(HttpStatusCode status) => WorkspaceFixtures.StatusResponse(status);

    /// <summary>The value of a query parameter, unescaped, or <see langword="null"/>.</summary>
    public static string? QueryValue(Uri uri, string name)
    {
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string key = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (string.Equals(key, name, StringComparison.Ordinal))
            {
                return equals < 0 ? string.Empty : Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
        }

        return null;
    }

    /// <summary>The queries of the requests to a path, in order, without the question mark.</summary>
    public static string[] Queries(CliHarness cli, string path) =>
        cli.RequestsTo(HttpMethod.Get, path).Select(request => request.Uri.Query.TrimStart('?')).ToArray();

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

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

    /// <summary>Fails unless the body of a request equals the JSON given, member order included.</summary>
    public static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.Equal(JsonNode.Parse(expected)!.ToJsonString(), JsonNode.Parse(request.Body)!.ToJsonString());
    }
}
