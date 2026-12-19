using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Apps;

public sealed class AppOperationsTests
{
    private static readonly Guid DomainId = Guid.Parse(WorkspaceFixtures.DomainId);

    private static readonly Guid OtherDomainId = Guid.Parse(WorkspaceFixtures.OtherDomainId);

    [Fact]
    public async Task Register_sends_the_request_with_empty_lists_and_a_fresh_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.AppsPath, HttpStatusCode.Created, Json(WorkspaceFixtures.IosAppObject(domainIds: [])));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        AppRegistration registration = await AppOperations.RegisterAsync(
            api,
            new CreateAppRequest { Platform = "ios", BundleId = "com.example.shop", TeamId = "ABCDE12345", StoreId = "123456789" },
            TestContext.Current.CancellationToken);

        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath));
        JsonNode expected = JsonNode.Parse(
            """{"platform":"ios","bundle_id":"com.example.shop","team_id":"ABCDE12345","cert_fingerprints":[],"store_id":"123456789","domain_ids":[]}""")!;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(post.Body!)), post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(Guid.Parse(WorkspaceFixtures.IosAppId), registration.App.Id);
        Assert.Empty(registration.DroppedDomainIds);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Register_reports_the_domain_ids_the_server_did_not_pair()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            HttpStatusCode.Created,
            Json(WorkspaceFixtures.AndroidAppObject(domainIds: [WorkspaceFixtures.DomainId])));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        AppRegistration registration = await AppOperations.RegisterAsync(
            api,
            new CreateAppRequest
            {
                Platform = "android",
                BundleId = "com.example.shop",
                CertFingerprints = [WorkspaceFixtures.Fingerprint],
                DomainIds = [DomainId, OtherDomainId],
            },
            TestContext.Current.CancellationToken);

        JsonNode body = JsonNode.Parse(Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)).Body!)!;
        Assert.Equal(WorkspaceFixtures.Fingerprint, body["cert_fingerprints"]![0]!.GetValue<string>());
        Assert.Equal(2, body["domain_ids"]!.AsArray().Count);
        Assert.Equal([OtherDomainId], registration.DroppedDomainIds);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_gets_the_change_apps_message()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => AppOperations.RegisterAsync(api, IosRequest(), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.",
            error.Message);
        Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
        Assert.Equal(403, Assert.IsType<KyberwareApiException>(error.InnerException).StatusCode);
    }

    [Fact]
    public async Task Other_refusals_are_left_to_the_caller()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.AppsPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "app-taken", "The application is already registered."));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => AppOperations.RegisterAsync(api, IosRequest(), TestContext.Current.CancellationToken));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal(ProblemCodes.AppTaken, error.Problem?.Type);
    }

    [Fact]
    public void Dropped_domain_ids_are_those_the_app_does_not_hold_each_once_in_the_order_sent()
    {
        AppResponse app = App(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.DomainId]));
        Guid third = Guid.Parse("0193a7c2-0000-7000-8000-00000000d003");

        IReadOnlyList<Guid> dropped = AppOperations.DroppedDomainIds([third, DomainId, OtherDomainId, third], app);

        Assert.Equal([third, OtherDomainId], dropped);
        Assert.Empty(AppOperations.DroppedDomainIds([], app));
        Assert.Empty(AppOperations.DroppedDomainIds([DomainId], app));
    }

    [Fact]
    public void A_clean_app_has_no_problems()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.IosAppObject());

        AppOperations.WriteProblems(capture.Writer, app, [], [app]);

        Assert.Empty(capture.Stdout);
        Assert.Empty(capture.Stderr);
    }

    [Fact]
    public void Problems_are_the_dropped_ids_the_server_warnings_and_a_missing_store_page()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        JsonObject withWarnings = WorkspaceFixtures.IosAppObject(storeId: null);
        withWarnings["warnings"] = WorkspaceFixtures.JsonStrings("First warning.", " ", " Second warning. ");
        AppResponse app = App(withWarnings);

        AppOperations.WriteProblems(capture.Writer, app, [OtherDomainId, Guid.Parse("0193a7c2-0000-7000-8000-00000000d003")], [app]);

        Assert.Empty(capture.Stdout);
        Assert.Equal(
            [
                "! The server did not pair the app with 0193a7c2-0000-7000-8000-00000000d002, 0193a7c2-0000-7000-8000-00000000d003: they are"
                    + " not domains of this workspace.",
                "! First warning.",
                "! Second warning.",
                "! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id. Set one"
                    + " with `kyberware apps edit com.example.shop --store-url <url>`.",
            ],
            capture.StderrLines);
    }

    [Fact]
    public void The_store_warning_names_an_app_outside_the_grammar_by_its_id()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        JsonObject json = WorkspaceFixtures.InjectionAppObject();
        json.Remove("store_id");
        AppResponse app = App(json);

        AppOperations.WriteProblems(capture.Writer, app, [], null);

        string line = Assert.Single(capture.StderrLines);
        Assert.EndsWith(
            "Set one with `kyberware apps edit " + WorkspaceFixtures.InjectionAppId + " --store-url <url>`.",
            line,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_android_app_never_gets_the_store_warning_and_shows_the_server_warning()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.AndroidAppObject(fingerprints: [], warnings: [WorkspaceFixtures.NoFingerprintWarning]));

        AppOperations.WriteProblems(capture.Writer, app, [], [app]);

        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], capture.StderrLines);
    }

    [Fact]
    public void Problems_are_warnings_in_the_machine_formats_too()
    {
        using OutputCapture capture = new(OutputFormat.Json);
        AppResponse app = App(WorkspaceFixtures.IosAppObject(storeId: null));

        AppOperations.WriteProblems(capture.Writer, app, [OtherDomainId], [app]);

        Assert.Empty(capture.Stdout);
        Assert.Equal(2, capture.StderrLines.Length);
    }

    [Fact]
    public void The_pairing_names_the_hosts_in_the_order_of_the_domain_list()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId, WorkspaceFixtures.DomainId]));

        AppOperations.WritePairing(capture.Writer, app, Domains());

        Assert.Equal(["· Paired with go.example.com, links.example.org."], capture.StdoutLines);
    }

    [Fact]
    public void The_pairing_names_domains_the_list_does_not_hold_by_their_id()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId, WorkspaceFixtures.DomainId]));
        IReadOnlyList<DomainResponse> one = [WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.DomainObject())];

        AppOperations.WritePairing(capture.Writer, app, one);
        AppOperations.WritePairing(capture.Writer, app, null);

        Assert.Equal(
            [
                "· Paired with go.example.com, " + WorkspaceFixtures.OtherDomainId + ".",
                "· Paired with " + WorkspaceFixtures.OtherDomainId + ", " + WorkspaceFixtures.DomainId + ".",
            ],
            capture.StdoutLines);
    }

    [Fact]
    public void An_unpaired_app_gets_no_pairing_and_no_next_step()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.IosAppObject(domainIds: []));

        AppOperations.WritePairing(capture.Writer, app, Domains());
        AppOperations.WriteNext(capture.Writer, app, Domains());

        Assert.Empty(capture.Stdout);
        Assert.Empty(capture.Stderr);
    }

    [Fact]
    public void The_next_step_verifies_the_first_paired_host()
    {
        using OutputCapture capture = new(OutputFormat.Table);
        AppResponse app = App(WorkspaceFixtures.IosAppObject(domainIds: [WorkspaceFixtures.OtherDomainId, WorkspaceFixtures.DomainId]));

        AppOperations.WriteNext(capture.Writer, app, Domains());
        AppOperations.WriteNext(capture.Writer, app, null);

        Assert.Equal(
            [
                "· Next: `kyberware domains verify go.example.com` checks the app association file.",
                "· Next: `kyberware domains verify " + WorkspaceFixtures.OtherDomainId + "` checks the app association file.",
            ],
            capture.StdoutLines);
    }

    [Fact]
    public void The_fingerprint_note_is_for_android_apps_with_fingerprints()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        AppOperations.WriteFingerprintNote(capture.Writer, App(WorkspaceFixtures.AndroidAppObject()));
        AppOperations.WriteFingerprintNote(capture.Writer, App(WorkspaceFixtures.AndroidAppObject(fingerprints: [])));
        AppOperations.WriteFingerprintNote(capture.Writer, App(WorkspaceFixtures.IosAppObject()));

        Assert.Equal(
            [
                "· The fingerprint must belong to the app signing key from Play Console (Test and release, App integrity), not to your"
                    + " upload key.",
            ],
            capture.StdoutLines);
    }

    private static CreateAppRequest IosRequest() =>
        new() { Platform = "ios", BundleId = "com.example.shop", TeamId = "ABCDE12345" };

    private static IReadOnlyList<DomainResponse> Domains() =>
    [
        WorkspaceFixtures.Read<DomainResponse>(WorkspaceFixtures.DomainObject()),
        WorkspaceFixtures.Read<DomainResponse>(
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false)),
    ];

    private static AppResponse App(JsonObject json) => WorkspaceFixtures.Read<AppResponse>(json);

    private static string Json(JsonObject json) => json.ToJsonString();
}
