using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>
/// A signed-in, interactive <see cref="CliHarness"/> whose fake server keeps a small workspace: the
/// reads of <c>kyberware setup</c> answer from it, and its writes change it (a domain added, switched
/// on or made default, an ownership record found, an app registered or paired, a link created, an SDK
/// key issued), so the checklist at the end shows what the run did. A test changes the lists before
/// the run, or answers a route on its own and calls the handlers here for the cases it does not change.
/// </summary>
internal sealed class SetupWorkspace : IDisposable
{
    /// <summary>The header every write carries.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>The slug the server generates when the link names none.</summary>
    public const string GeneratedSlug = "Gen4Slug";

    /// <summary>The target URL the tests answer.</summary>
    public const string Target = LinkFixtures.TargetUrl;

    /// <summary>The heading line of every run against the fixture server and workspace.</summary>
    public const string Heading = "Kyberware setup  · go.example.test · workspace Acme Corp";

    /// <summary>The information line after the heading that lists the steps.</summary>
    public const string StepsLine = "· Steps: domain, DNS check, app, first link, SDK key (optional). Steps that are done are skipped.";

    /// <summary>The information line after the heading on how to stop.</summary>
    public const string StopLine =
        "· Press Ctrl+C at any question to stop. What is done stays done; run `kyberware setup` again to continue.";

    /// <summary>The information line after the checklist at the end.</summary>
    public const string StatusLine = "· See what needs attention: `kyberware status`";

    /// <summary>The error line after Ctrl+C.</summary>
    public const string StoppedLine = "✗ Setup was stopped.";

    /// <summary>The hint line after Ctrl+C.</summary>
    public const string StoppedHint = "  What is done stays done; run `kyberware setup` again to continue.";

    /// <summary>The hint line of every refusal of the key.</summary>
    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    /// <summary>The question of the domain step in a workspace without a domain.</summary>
    public const string DomainQuestion = "Domain for your short links, for example go.example.com:";

    /// <summary>The first question of the DNS step for a domain waiting for its DNS record.</summary>
    public const string CheckRecordQuestion = "Publish the record at your DNS provider first. Check for it now?";

    /// <summary>The question of the DNS step after a check that did not find the record.</summary>
    public const string KeepCheckingQuestion = "Keep checking every 30 seconds for up to 10 minutes?";

    /// <summary>The question of the DNS step for an active domain whose HTTPS check has not passed.</summary>
    public const string CheckHttpsQuestion = "Check https://go.example.com and its app association files now?";

    /// <summary>The first question of the app step in a workspace without an app.</summary>
    public const string AddAppQuestion = "Add your mobile app now? Links can then open it on phones.";

    /// <summary>The platform question of the app step.</summary>
    public const string PlatformQuestion = "Platform, ios or android:";

    /// <summary>The bundle id question of an iOS app.</summary>
    public const string BundleIdQuestion = "Bundle id, for example com.example.shop:";

    /// <summary>The team id question of an iOS app.</summary>
    public const string TeamIdQuestion = "Apple team id, 10 letters and digits (developer.apple.com, Membership):";

    /// <summary>The optional App Store id question of an iOS app.</summary>
    public const string AppStoreIdQuestion = "App Store id, the digits after \"id\" in its App Store address (Enter to skip):";

    /// <summary>The package name question of an Android app.</summary>
    public const string PackageNameQuestion = "Package name, for example com.example.shop:";

    /// <summary>The optional fingerprint question of an Android app.</summary>
    public const string FingerprintQuestion =
        "SHA-256 fingerprint of the app signing key, from Play Console under Protected with Play, Play app signing (Enter to skip):";

    /// <summary>The question after an app was registered.</summary>
    public const string AnotherAppQuestion = "Add another app, for example for the other platform?";

    /// <summary>The association question after an app was added or paired.</summary>
    public const string CheckAppFilesQuestion = "Check the app association files on go.example.com now?";

    /// <summary>The first question of the link step in a workspace without a link.</summary>
    public const string CreateLinkQuestion = "Create your first short link now?";

    /// <summary>The target URL question of the link step.</summary>
    public const string TargetQuestion = "Target URL, where the link sends people, for example https://example.com/page:";

    /// <summary>The slug question of the link step on the fixture domain.</summary>
    public const string SlugQuestion = "Slug, the part after go.example.com/ (Enter for a generated one):";

    /// <summary>The question of the link step when the workspace has apps.</summary>
    public const string OpenAppQuestion = "Open your app on phones that have it?";

    /// <summary>The SDK key question for the fixture iOS app.</summary>
    public const string IosSdkKeyQuestion = "Create an SDK key for iOS · com.example.shop? The Kyberware SDK in your app needs it.";

    /// <summary>The SDK key question for the fixture Android app.</summary>
    public const string AndroidSdkKeyQuestion = "Create an SDK key for Android · com.example.shop? The Kyberware SDK in your app needs it.";

    /// <summary>The line after a domain was added in an empty workspace.</summary>
    public const string DomainAdded = "✓ Domain go.example.com added. It is the default domain for new links.";

    /// <summary>The done line of the fixture domain.</summary>
    public const string DomainDone = "✓ Domain: go.example.com, default";

    /// <summary>The done line of the DNS check of the fixture domain, checked at <see cref="WorkspaceFixtures.LastCheckedAt"/>.</summary>
    public const string DnsDone = "✓ DNS check: https://go.example.com answers · checked 2026-11-30 09:00";

    /// <summary>The done line of the fixture iOS app alone.</summary>
    public const string AppDone = "✓ App: iOS · com.example.shop";

    /// <summary>The done line of the fixture link.</summary>
    public const string LinkDone = "✓ First link: go.example.com/autumn";

    /// <summary>The done line of the fixture SDK key.</summary>
    public const string SdkKeyDone = "✓ SDK key: SdKy1234 for iOS · com.example.shop";

    /// <summary>The line that asks to point the domain at the edge before the HTTPS check.</summary>
    public const string PointAtEdge = "· go.example.com must point at your Kyberware edge in DNS (an A, AAAA or CNAME record).";

    /// <summary>The line after the association check was declined.</summary>
    public const string CheckLater = "· Skipped. Check it later: `kyberware domains verify go.example.com`";

    /// <summary>The line after adding an app was declined.</summary>
    public const string AddAppLater =
        "· Skipped. Add it later: `kyberware apps add ios <bundle-id> --team-id <team-id>` or"
        + " `kyberware apps add android <package-name> --fingerprint <sha256>`";

    /// <summary>The line after creating a link was declined.</summary>
    public const string CreateLinkLater = "· Skipped. Create one later: `kyberware links create <url>`";

    /// <summary>The line after a passed association check.</summary>
    public const string Passed = "✓ go.example.com passed every check.";

    /// <summary>The detail of a passed DNS check.</summary>
    public const string Resolves = "The host resolves to a public address.";

    /// <summary>The detail of a passed HTTPS check.</summary>
    public const string Answers = "The host answered over HTTPS with a certificate this engine trusts.";

    /// <summary>The detail of a passed association file check.</summary>
    public const string Present = "The association file is present, well formed and lists the expected identifiers.";

    /// <summary>The app ids the fake server answers SDK key and app routes for.</summary>
    private static readonly string[] AppIds =
    [
        WorkspaceFixtures.IosAppId,
        WorkspaceFixtures.AndroidAppId,
        WorkspaceFixtures.OtherAppId,
        WorkspaceFixtures.InjectionAppId,
    ];

    /// <summary>The domain ids the fake server answers domain routes for.</summary>
    private static readonly string[] DomainIds = [WorkspaceFixtures.DomainId, WorkspaceFixtures.OtherDomainId];

    private SetupWorkspace()
    {
        Cli = new CliHarness { Interactive = true };
    }

    /// <summary>The first three lines of every run that gets past its checks: the heading and the two information lines.</summary>
    public static string[] Intro => [Heading, StepsLine, StopLine];

    /// <summary>The DNS record block of the fixture domain, as the table shows it.</summary>
    public static string[] RecordBlock =>
    [
        string.Empty,
        "DNS record",
        "  Name   " + WorkspaceFixtures.TxtHost,
        "  Type   TXT",
        "  Value  " + WorkspaceFixtures.TxtValue,
    ];

    /// <summary>The lines of the DNS step for the fixture domain waiting for DNS, up to its first question.</summary>
    public static string[] RecordLines =>
    [
        "· Prove that you own go.example.com: publish this DNS record at your DNS provider.",
        .. RecordBlock,
        "· If your DNS provider adds the domain by itself, enter only the part before your zone, for example _kyberware-verify.go"
            + " for go.example.com.",
        "· Until it is verified, another workspace can take go.example.com: at any time with a DNS record of its own, or without one"
            + " after 24 hours (the server's default) while the domain has no links and no apps, and no visitor used it.",
    ];

    /// <summary>The checklist of <see cref="WorkspaceFixtures.AllOkVerification"/> on the fixture domain, with the notice.</summary>
    public static string[] AllOkChecks =>
    [
        string.Empty,
        "Checks of go.example.com  2026-12-01 11:59",
        CheckItem("✓", "DNS", Resolves),
        CheckItem("✓", "HTTPS", Answers),
        CheckItem("✓", "Apple file", Present),
        CheckItem("✓", "Android file", Present),
        "· " + WorkspaceFixtures.PropagationNotice,
    ];

    /// <summary>The harness, signed in to the default profile and at a terminal.</summary>
    public CliHarness Cli { get; }

    /// <summary>The domains, in list order (by host).</summary>
    public List<JsonObject> Domains { get; } = [];

    /// <summary>The apps, in list order.</summary>
    public List<JsonObject> Apps { get; } = [];

    /// <summary>The links, newest first.</summary>
    public List<JsonObject> Links { get; } = [];

    /// <summary>The SDK keys per app id, newest first.</summary>
    public Dictionary<string, List<JsonObject>> SdkKeys { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// What the server stores for a new domain, from its host and id: by default a server that does not
    /// require DNS ownership (active, never checked).
    /// </summary>
    public Func<string, string, JsonObject> NewDomain { get; set; } =
        (host, id) => WorkspaceFixtures.UncheckedDomainObject(host, id);

    /// <summary>Whether the DNS ownership check of a given attempt (1 for the first) finds the record.</summary>
    public Func<int, bool> RecordFound { get; set; } = _ => false;

    /// <summary>The answer of the association check (<c>POST …/verify</c>), from the host and id.</summary>
    public Func<string, string, JsonObject> Association { get; set; } =
        (host, id) => WorkspaceFixtures.AllOkVerification(host, id);

    /// <summary>How many DNS ownership checks the server answered.</summary>
    public int OwnershipChecks { get; private set; }

    /// <summary>The questions asked so far, in order.</summary>
    public List<string> Questions => Cli.Prompt.Questions;

    /// <summary>Signs in, answers the workspace's routes and returns the workspace, empty.</summary>
    public static async Task<SetupWorkspace> StartAsync()
    {
        SetupWorkspace workspace = new();
        await workspace.Cli.SeedSignedInAsync();
        workspace.Install();
        return workspace;
    }

    /// <summary>A workspace that is set up: an active default domain whose checks passed, a paired iOS app with an active SDK key, one link.</summary>
    public static async Task<SetupWorkspace> StartDoneAsync()
    {
        SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.DomainObject());
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        workspace.Links.Add(LinkFixtures.LinkObject());
        workspace.SdkKeys[WorkspaceFixtures.IosAppId] = [WorkspaceFixtures.SdkKeyObject()];
        return workspace;
    }

    /// <summary>One item line of a checklist: two spaces, the mark, a space, the label padded and the text.</summary>
    public static string CheckItem(string mark, string label, string text, int width = 15) =>
        "  " + mark + " " + label.PadRight(width) + text;

    /// <summary>
    /// One detail line under an item of a checklist whose labels are padded to <paramref name="labelWidth"/>:
    /// the detail label padded to <paramref name="detailWidth"/>, then the value.
    /// </summary>
    public static string Detail(string label, string value, int detailWidth, int labelWidth = 13) =>
        new string(' ', 4 + labelWidth) + label.PadRight(detailWidth) + value;

    /// <summary>Lines a console may have wrapped, joined with single spaces (each line trimmed).</summary>
    public static string Flat(IEnumerable<string> lines) =>
        string.Join(' ', lines.Select(line => line.Trim()).Where(line => line.Length > 0));

    /// <summary>The JSON body of a request.</summary>
    public static JsonObject BodyOf(CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        return Assert.IsType<JsonObject>(JsonNode.Parse(request.Body));
    }

    /// <summary>Fails unless the request body is the JSON document <paramref name="expected"/> (member order aside).</summary>
    public static void AssertBody(string expected, CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(request.Body)), "The body was " + request.Body);
    }

    /// <summary>Queues answers to the text questions, in order.</summary>
    public void Answer(params string[] answers)
    {
        foreach (string answer in answers)
        {
            Cli.Prompt.Answers.Enqueue(answer);
        }
    }

    /// <summary>Queues answers to the yes/no questions, in order.</summary>
    public void Confirm(params bool[] answers)
    {
        foreach (bool answer in answers)
        {
            Cli.Prompt.Confirmations.Enqueue(answer);
        }
    }

    /// <summary>Runs <c>kyberware setup</c> with further options.</summary>
    public Task<int> RunAsync(params string[] options) => Cli.RunAsync(["setup", .. options]);

    /// <summary>The requests the fake server received, as <c>METHOD /path?query</c>.</summary>
    public string[] RequestLines() => [.. Cli.Requests.Select(request => request.Method.Method + " " + request.Uri.PathAndQuery)];

    /// <summary>The writes the fake server received (every method but GET).</summary>
    public List<CapturedRequest> Writes() => Cli.Requests.Where(request => request.Method != HttpMethod.Get).ToList();

    /// <summary>
    /// Fails unless every write carried its own <c>Idempotency-Key</c> (a GUID), no read carried one,
    /// every request carried the key in use as its bearer token and nothing leaked the key.
    /// </summary>
    public void AssertKeys()
    {
        List<string> keys = [];
        foreach (CapturedRequest request in Cli.Requests)
        {
            bool hasKey = request.Headers.TryGetValue(IdempotencyHeader, out string? key);
            if (request.Method == HttpMethod.Get)
            {
                Assert.False(hasKey, "A read carried an Idempotency-Key.");
                continue;
            }

            Assert.True(hasKey, "A write carried no Idempotency-Key.");
            Assert.True(Guid.TryParseExact(key, "D", out _), "The Idempotency-Key is not a GUID.");
            keys.Add(key!);
        }

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Cli.AssertBearerOnEveryRequest();
        Cli.AssertNoSecretLeaked();
    }

    /// <summary>Answers a method and path with a 403 framework problem document.</summary>
    public void Forbid(HttpMethod method, string path) =>
        Cli.AnswerWith(method, path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>Answers <c>POST /api/v1/domains</c> as the server does: stores <see cref="NewDomain"/> with the body's default mark.</summary>
    public HttpResponseMessage CreateDomain()
    {
        JsonObject body = BodyOf(Cli.Requests[^1]);
        string host = body["host"]!.GetValue<string>().Trim();
        string id = DomainIds.First(candidate => Domains.All(domain => !string.Equals(Id(domain), candidate, StringComparison.Ordinal)));
        JsonObject domain = NewDomain(host, id);
        domain["is_default"] = body["is_default"]?.GetValue<bool>() ?? false;
        Domains.Add(domain);
        Domains.Sort((left, right) => string.CompareOrdinal(left["host"]!.GetValue<string>(), right["host"]!.GetValue<string>()));
        return Json(HttpStatusCode.Created, domain);
    }

    /// <summary>Answers <c>POST /api/v1/apps</c> as the server does: stores the app the body describes.</summary>
    public HttpResponseMessage CreateApp()
    {
        JsonObject body = BodyOf(Cli.Requests[^1]);
        string platform = body["platform"]!.GetValue<string>();
        string preferred = string.Equals(platform, "ios", StringComparison.Ordinal)
            ? WorkspaceFixtures.IosAppId
            : WorkspaceFixtures.AndroidAppId;
        string id = Apps.Any(app => string.Equals(Id(app), preferred, StringComparison.Ordinal)) ? WorkspaceFixtures.OtherAppId : preferred;
        JsonArray fingerprints = body["cert_fingerprints"]?.DeepClone().AsArray() ?? new JsonArray();
        JsonObject app = new()
        {
            ["id"] = id,
            ["tenant_id"] = WorkspaceFixtures.TenantId,
            ["platform"] = platform,
            ["bundle_id"] = body["bundle_id"]!.GetValue<string>(),
            ["cert_fingerprints"] = fingerprints,
            ["domain_ids"] = body["domain_ids"]?.DeepClone() ?? new JsonArray(),
            ["warnings"] = string.Equals(platform, "android", StringComparison.Ordinal) && fingerprints.Count == 0
                ? WorkspaceFixtures.JsonStrings(WorkspaceFixtures.NoFingerprintWarning)
                : new JsonArray(),
            ["created_at"] = "2026-12-01T12:00:00+00:00",
        };
        foreach (string member in new[] { "team_id", "store_id", "store_url" })
        {
            if (body[member] is JsonNode value)
            {
                app[member] = value.DeepClone();
            }
        }

        Apps.Add(app);
        return Json(HttpStatusCode.Created, app);
    }

    /// <summary>Answers <c>POST /api/v1/links</c> as the server does: stores the link, newest first.</summary>
    public HttpResponseMessage CreateLink()
    {
        JsonObject body = BodyOf(Cli.Requests[^1]);
        string domainId = body["domain_id"]!.GetValue<string>();
        JsonObject domain = Domains.First(candidate => string.Equals(Id(candidate), domainId, StringComparison.Ordinal));
        string slug = body["slug"]?.GetValue<string>() ?? GeneratedSlug;
        JsonObject link = LinkFixtures.LinkObject(slug, host: domain["host"]!.GetValue<string>(), domainId: domainId, version: 1);
        link["target_url"] = body["target_url"]!.DeepClone();
        link["routing_rules"] = body["routing_rules"]?.DeepClone() is JsonArray { Count: > 0 } rules
            ? rules
            : new JsonArray(LinkFixtures.DefaultRule(body["target_url"]!.GetValue<string>()));
        Links.Insert(0, link);
        return Json(HttpStatusCode.Created, link);
    }

    /// <summary>Answers an ownership check of a domain; a found record verifies and switches on the stored domain.</summary>
    public HttpResponseMessage CheckOwnership(string id)
    {
        OwnershipChecks++;
        JsonObject domain = DomainWithId(id);
        string host = domain["host"]!.GetValue<string>();
        bool found = RecordFound(OwnershipChecks);
        if (found)
        {
            domain["ownership_verified_at"] = WorkspaceFixtures.CheckedAt;
            domain["is_active"] = true;
        }

        return Json(HttpStatusCode.OK, WorkspaceFixtures.OwnershipVerification(found, host, id));
    }

    public void Dispose() => Cli.Dispose();

    /// <summary>The id of a stored object.</summary>
    private static string Id(JsonObject item) => item["id"]!.GetValue<string>();

    /// <summary>A JSON answer.</summary>
    private static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) => CliHarness.JsonResponse(status, body.ToJsonString());

    /// <summary>A page document of copies of the items.</summary>
    private static string Page(List<JsonObject> items) =>
        WorkspaceFixtures.Page(items.Select(item => item.DeepClone().AsObject()));

    /// <summary>The 404 problem document of the server.</summary>
    private static HttpResponseMessage NotFound() =>
        CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found");

    /// <summary>The stored domain with an id.</summary>
    private JsonObject DomainWithId(string id) =>
        Domains.First(domain => string.Equals(Id(domain), id, StringComparison.Ordinal));

    /// <summary>Answers a change of a stored object: the members of the request body replace its members.</summary>
    private HttpResponseMessage Patch(JsonObject? item)
    {
        if (item is null)
        {
            return NotFound();
        }

        foreach ((string member, JsonNode? value) in BodyOf(Cli.Requests[^1]))
        {
            item[member] = value?.DeepClone();
        }

        return Json(HttpStatusCode.OK, item);
    }

    /// <summary>Answers the association check of a stored domain and records its statuses as the server does.</summary>
    private HttpResponseMessage Verify(string id)
    {
        JsonObject domain = DomainWithId(id);
        JsonObject answer = Association(domain["host"]!.GetValue<string>(), id);
        foreach (JsonNode? check in answer["checks"]!.AsArray())
        {
            string member = check!["kind"]!.GetValue<string>() switch
            {
                "tls" => "tls_status",
                "aasa" => "aasa_status",
                "assetlinks" => "assetlinks_status",
                _ => string.Empty,
            };
            if (member.Length > 0)
            {
                domain[member] = check["status"]!.GetValue<string>();
            }
        }

        domain["last_verified_at"] = WorkspaceFixtures.CheckedAt;
        return Json(HttpStatusCode.OK, answer);
    }

    /// <summary>Answers <c>POST /api/v1/apps/{id}/sdk-keys</c>: issues <see cref="WorkspaceFixtures.SdkSecret"/>.</summary>
    private HttpResponseMessage CreateSdkKey(string appId)
    {
        if (!SdkKeys.TryGetValue(appId, out List<JsonObject>? keys))
        {
            keys = [];
            SdkKeys[appId] = keys;
        }

        keys.Insert(0, WorkspaceFixtures.SdkKeyObject(appId: appId, createdAt: "2026-12-01T12:00:00+00:00"));
        return Json(HttpStatusCode.Created, WorkspaceFixtures.SdkKeyCreatedObject(appId));
    }

    /// <summary>Answers the routes of the workspace.</summary>
    private void Install()
    {
        CliHarness cli = Cli;
        cli.AnswerTenant();
        cli.AnswerWith(HttpMethod.Get, WorkspaceFixtures.DomainsPath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, Page(Domains)));
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.DomainsPath, _ => CreateDomain());
        cli.AnswerWith(HttpMethod.Get, WorkspaceFixtures.AppsPath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, Page(Apps)));
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ => CreateApp());
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceFixtures.LinksPath,
            _ => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(Links.Take(2).Select(link => link.DeepClone().AsObject()))));
        cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.LinksPath, _ => CreateLink());

        foreach (string id in DomainIds)
        {
            cli.AnswerWith(HttpMethod.Get, WorkspaceFixtures.DomainPath(id), _ =>
                Domains.Any(domain => string.Equals(Id(domain), id, StringComparison.Ordinal))
                    ? Json(HttpStatusCode.OK, DomainWithId(id))
                    : NotFound());
            cli.AnswerWith(
                HttpMethod.Patch,
                WorkspaceFixtures.DomainPath(id),
                _ => Patch(Domains.FirstOrDefault(domain => string.Equals(Id(domain), id, StringComparison.Ordinal))));
            cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.VerifyOwnershipPath(id), _ => CheckOwnership(id));
            cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.VerifyPath(id), _ => Verify(id));
        }

        foreach (string id in AppIds)
        {
            cli.AnswerWith(HttpMethod.Get, WorkspaceFixtures.SdkKeysPath(id), _ =>
                CliHarness.JsonResponse(HttpStatusCode.OK, Page(SdkKeys.GetValueOrDefault(id) ?? [])));
            cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.SdkKeysPath(id), _ => CreateSdkKey(id));
            cli.AnswerWith(
                HttpMethod.Patch,
                WorkspaceFixtures.AppPath(id),
                _ => Patch(Apps.FirstOrDefault(app => string.Equals(Id(app), id, StringComparison.Ordinal))));
        }
    }
}
