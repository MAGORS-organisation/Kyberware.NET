using System.Net;

using Kyberware.Cli.Http;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Commands.Export;
using Kyberware.Cli.Tests.Commands.Webhooks;
using Kyberware.Cli.Tests.Commands.Workspaces;
using Kyberware.Cli.Tests.Watch;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// A 404 with the reason <c>unknown_path</c> is about the operation, not about the object. A script reads exit code 3 as
/// "it is already gone", so no command may answer with it here.
/// </summary>
public sealed class UnknownOperationTests
{
    [Theory]
    [InlineData("apps remove com.example.shop --yes", "DELETE", WorkspaceFixtures.AppsPath + "/" + WorkspaceFixtures.IosAppId)]
    [InlineData(
        "apps sdk-keys revoke com.example.shop SdKy1234 --yes",
        "DELETE",
        WorkspaceFixtures.AppsPath + "/" + WorkspaceFixtures.IosAppId + "/sdk-keys/" + WorkspaceFixtures.SdkKeyId)]
    [InlineData("domains verify go.example.com", "POST", WorkspaceFixtures.DomainsPath + "/" + WorkspaceFixtures.DomainId + "/verify")]
    [InlineData("domains history go.example.com", "GET", WorkspaceFixtures.DomainsPath + "/" + WorkspaceFixtures.DomainId + "/verifications")]
    [InlineData("keys revoke ci-links --yes", "DELETE", WorkspaceFixtures.ApiKeysPath + "/" + WorkspaceFixtures.EditorKeyId)]
    [InlineData("links get " + LinkFixtures.LinkId, "GET", LinkFixtures.LinkPath)]
    [InlineData("links delete autumn --yes", "DELETE", LinkFixtures.LinkPath)]
    [InlineData("links versions autumn", "GET", LinkFixtures.LinkPath + "/versions")]
    [InlineData("links templates get " + LinkFixtures.TemplateId, "GET", "/api/v1/links/templates/" + LinkFixtures.TemplateId)]
    [InlineData("links templates delete Autumn --yes", "DELETE", "/api/v1/links/templates/" + LinkFixtures.TemplateId)]
    [InlineData("webhooks remove 1c4b7a90 --yes", "DELETE", WebhookFixtures.WebhooksPath + "/" + WebhookFixtures.ActiveId)]
    [InlineData("webhooks test 1c4b7a90", "POST", WebhookFixtures.WebhooksPath + "/" + WebhookFixtures.ActiveId + "/test")]
    [InlineData("webhooks deliveries replay 9f3a4b06", "POST", WebhookFixtures.DeliveriesPath + "/" + WebhookFixtures.GivenUpId + "/replay")]
    [InlineData("workspaces delete acme --yes", "DELETE", WorkspaceJson.TenantsPath + "/" + WorkspaceJson.AcmeId)]
    [InlineData("workspaces edit acme --name New", "PATCH", WorkspaceJson.TenantsPath + "/" + WorkspaceJson.AcmeId)]
    [InlineData("workspace edit --name New", "PATCH", WorkspaceJson.OwnPath)]
    [InlineData("abuse decide 3a2c1d57 --decision resolved --note Checked", "POST", AbuseFixtures.QueuePath + "/" + AbuseFixtures.ReportA + "/decision")]
    [InlineData("abuse quarantine " + LinkFixtures.LinkId + " --reason Phishing --yes", "POST", AbuseFixtures.QuarantinePath)]
    [InlineData("abuse release " + LinkFixtures.LinkId + " --reason Checked --yes", "POST", AbuseFixtures.ReleasePath)]
    [InlineData("export -o -", "GET", ExportArchives.ExportPath)]
    public async Task An_operation_that_the_server_does_not_have_is_no_missing_object(string command, string method, string path)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(new HttpMethod(method), path, _ => UnknownPath());

        int exit = await cli.RunAsync(command.Split(' '));

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            ["✗ The server does not have this operation. It may run a different Kyberware version.", "  " + KyberwareApiClient.VersionHint],
            cli.StderrLines[^2..]);
        Assert.Single(cli.RequestsTo(new HttpMethod(method), path));
    }

    [Fact]
    public async Task A_live_stream_that_the_server_does_not_have_is_no_missing_object()
    {
        // The command has a sentence of its own for this, but the same exit code.
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(HttpMethod.Get, WatchTestData.StreamPath, _ => UnknownPath());

        int exit = await cli.RunAsync("watch", "--json", "--stop-after", "10s");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal("✗ This server has no live statistics stream.", cli.StderrLines[0]);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WatchTestData.StreamPath));
    }

    private static HttpResponseMessage UnknownPath() => CliHarness.JsonResponse(
        HttpStatusCode.NotFound,
        """
        {"type":"https://kyberware.net/problems/not-found","title":"This server has no such path.","status":404,
         "detail":"Look at the path, and at the form of each identifier in it.","reason":"unknown_path","trace_id":"00-trace"}
        """,
        "application/problem+json");

    /// <summary>Answers each list with one object, so that the commands find what they are about.</summary>
    private static void AnswerWorkspace(CliHarness cli)
    {
        cli.AnswerTenant();
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.Answer(WorkspaceFixtures.SdkKeysPath(), HttpStatusCode.OK, WorkspaceFixtures.SdkKeys(WorkspaceFixtures.SdkKeyObject()));
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.EditorKeyObject());
        cli.Answer(WorkspaceFixtures.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        cli.Answer("/api/v1/links/templates", HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(cli, WebhookFixtures.GivenUp());
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.QueuePath, AbuseFixtures.A());
    }
}
