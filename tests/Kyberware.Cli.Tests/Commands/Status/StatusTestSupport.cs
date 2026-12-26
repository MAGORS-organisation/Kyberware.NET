using System.Net;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands.Status;

/// <summary>
/// Answers the reads of <c>kyberware status</c> on a harness's fake server, and lists the requests as
/// <c>METHOD /path?query</c> lines.
/// </summary>
internal static class StatusTestSupport
{
    /// <summary>The requests the reads of an all-green workspace make, in order.</summary>
    public static readonly string[] GreenRequests =
    [
        "GET /api/v1/tenants/me",
        "GET /api/v1/domains?limit=200",
        "GET /api/v1/apps?limit=200",
        "GET /api/v1/links?include_quarantined=true&limit=2",
        "GET " + WorkspaceFixtures.SdkKeysPath() + "?limit=200",
        "GET /api/v1/api-keys?limit=200",
        "GET /api/v1/webhooks?limit=200",
        "GET /api/v1/webhooks/deliveries?limit=100",
        "GET /api/v1/abuse-reports?status=new&limit=200",
    ];

    /// <summary>
    /// Answers every read with an all-green owner workspace: the workspace, one active default domain
    /// whose checks passed, a paired iOS app with a store id and an active SDK key, one link, the key in
    /// use as the only API key, one active webhook with a delivered delivery, and no abuse report.
    /// </summary>
    public static void AnswerGreen(CliHarness cli)
    {
        cli.AnswerTenant();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerLinks(cli, LinkFixtures.LinkObject());
        AnswerSdkKeys(cli, WorkspaceFixtures.IosAppId, WorkspaceFixtures.SdkKeyObject());
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject());
        AnswerWebhooks(cli, WorkspaceFixtures.WebhookObject());
        AnswerDeliveries(cli, WorkspaceFixtures.DeliveryObject());
        AnswerAbuseReports(cli, 0);
    }

    /// <summary>
    /// Answers every read with the workspace of the part 6 spec example (§1.21): a default domain waiting
    /// for its DNS record, a paired iOS app without an SDK key, no link, the bootstrap key next to the key
    /// in use, one active webhook without failed deliveries, and no abuse report.
    /// </summary>
    public static void AnswerSpecExample(CliHarness cli)
    {
        cli.AnswerTenant();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.PendingDomainObject());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerLinks(cli);
        AnswerSdkKeys(cli, WorkspaceFixtures.IosAppId);
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());
        AnswerWebhooks(cli, WorkspaceFixtures.WebhookObject());
        AnswerDeliveries(cli, WorkspaceFixtures.DeliveryObject());
        AnswerAbuseReports(cli, 0);
    }

    /// <summary>Answers <c>GET /api/v1/links</c> with a page of links.</summary>
    public static void AnswerLinks(CliHarness cli, params JsonObject[] links) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(links));

    /// <summary>Answers <c>GET /api/v1/apps/{id}/sdk-keys</c> with a page of keys.</summary>
    public static void AnswerSdkKeys(CliHarness cli, string appId, params JsonObject[] keys) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.SdkKeysPath(appId), HttpStatusCode.OK, WorkspaceFixtures.SdkKeys(keys));

    /// <summary>Answers <c>GET /api/v1/webhooks</c> with a page of webhooks.</summary>
    public static void AnswerWebhooks(CliHarness cli, params JsonObject[] webhooks) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.WebhooksPath, HttpStatusCode.OK, WorkspaceFixtures.Webhooks(webhooks));

    /// <summary>Answers <c>GET /api/v1/webhooks/deliveries</c> with a page of deliveries.</summary>
    public static void AnswerDeliveries(CliHarness cli, params JsonObject[] deliveries) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.DeliveriesPath, HttpStatusCode.OK, WorkspaceFixtures.Deliveries(deliveries));

    /// <summary>Answers <c>GET /api/v1/abuse-reports</c> with a number of new reports.</summary>
    public static void AnswerAbuseReports(CliHarness cli, int count) =>
        cli.Answer(HttpMethod.Get, WorkspaceFixtures.AbuseReportsPath, HttpStatusCode.OK, WorkspaceFixtures.AbuseReports(count));

    /// <summary>Answers <c>GET</c> on a path with a framework problem document of a status, such as 403, 404 or 500.</summary>
    public static void AnswerStatusCode(CliHarness cli, string path, HttpStatusCode status) =>
        cli.AnswerWith(HttpMethod.Get, path, _ => WorkspaceFixtures.StatusResponse(status));

    /// <summary>The requests the fake server received, as <c>METHOD /path?query</c>.</summary>
    public static string[] Requests(CliHarness cli) =>
        [.. cli.Requests.Select(request => request.Method.Method + " " + request.Uri.PathAndQuery)];

    /// <summary>Fails unless every request was a GET without an <c>Idempotency-Key</c>.</summary>
    public static void AssertReadsOnly(CliHarness cli)
    {
        Assert.NotEmpty(cli.Requests);
        Assert.All(cli.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.DoesNotContain(cli.Requests, request => request.Headers.ContainsKey("Idempotency-Key"));
    }
}
