using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Domain.WellKnown;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.WellKnown;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// The two association files, served per host from the applications registered on the link domain.
/// </summary>
/// <remarks>
/// <para>
/// Both endpoints fail silently when they are wrong, which is what makes them worth an integration
/// test rather than a unit test of the builder. An empty document, a redirect on the way, or a
/// content type carrying a charset parameter all produce the same symptom — the application is
/// simply never opened — and none of them produce an error anywhere.
/// </para>
/// <para>
/// The documents are checked with the product's own <see cref="WellKnownValidator"/>, which is the
/// same code the nightly domain verification runs against a customer's live domain. If the
/// validator and the builder ever disagree, the customer finds out; here, the test does.
/// </para>
/// </remarks>
public sealed class WellKnownEndpointTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task Aasa_OnAVerifiedDomainWithAnIosApp_Is200ApplicationJsonWithNoRedirect()
    {
        string host = TestSeed.UniqueHost("aasa-ios");
        Guid tenantId = await TestSeed.TenantAsync(Database, "aasa-ios", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.AppAsync(
            Database,
            tenantId,
            domainId,
            "ios",
            "sk.example.app",
            "TEAM123456",
            "https://apps.apple.com/app/id1",
            "example",
            cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AppleAppSiteAssociation}")),
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);

        // Apple is unforgiving about this one: "application/json; charset=utf-8" is not
        // "application/json", and the association silently never forms.
        Assert.Equal(WellKnownDocument.JsonContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Content.Headers.ContentType?.CharSet);

        string body = await response.Content.ReadAsStringAsync(Ct);

        IReadOnlyList<WellKnownValidationIssue> issues = WellKnownValidator.ValidateAasa(
            body,
            response.Content.Headers.ContentType?.MediaType,
            (int)response.StatusCode,
            redirectCount: 0,
            ["TEAM123456.sk.example.app"]);

        Assert.DoesNotContain(issues, issue => issue.IsError);

        // The Apple shape, checked structurally as well as through the validator.
        using JsonDocument document = JsonDocument.Parse(body);

        JsonElement details = document.RootElement
            .GetProperty("applinks")
            .GetProperty("details");

        Assert.Equal(JsonValueKind.Array, details.ValueKind);
        Assert.Equal("TEAM123456.sk.example.app", details[0].GetProperty("appIDs")[0].GetString());

        JsonElement components = details[0].GetProperty("components");

        Assert.Equal(JsonValueKind.Array, components.ValueKind);
        AssertExcludesThePlatformsOwnPaths(components);
    }

    [RequiresDockerFact]
    public async Task Aasa_OnADomainWithNoIosApp_Is404AndNotAnEmptyDocument()
    {
        // This is the whole reason the handler answers 404: Apple accepts an empty but well formed
        // document as a valid negative answer and caches it for about a week, during which the
        // domain's universal links are simply dead. A 404 is retried.
        string host = TestSeed.UniqueHost("aasa-none");
        Guid tenantId = await TestSeed.TenantAsync(Database, "aasa-none", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        // An Android application on the same host, so the domain is real and only the iOS side is
        // missing — the case that would otherwise produce "applinks with an empty details array".
        _ = await TestSeed.AppAsync(
            Database,
            tenantId,
            domainId,
            "android",
            "sk.example.app",
            playSigningFingerprints: ["AA:BB:CC"],
            cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AppleAppSiteAssociation}")),
            Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("applinks", body, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task AssetLinks_OnADomainWithAnAndroidApp_Is200WithThePlaySigningFingerprintFirst()
    {
        // With Play App Signing the certificate that matters on a device is the one Google
        // re-signs with. Publishing only the local upload certificate is the single most common
        // reason App Links work in a debug build and fail in production.
        string host = TestSeed.UniqueHost("assetlinks");
        Guid tenantId = await TestSeed.TenantAsync(Database, "assetlinks", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        Guid appId = await TestSeed.AppAsync(
            Database,
            tenantId,
            domainId,
            "android",
            "sk.example.app",
            playSigningFingerprints: ["11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00"],
            cancellationToken: Ct);

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE apps SET cert_fingerprints = $2 WHERE id = $1",
            [
                appId,
                new[] { "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89" },
            ],
            Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AssetLinks}")),
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WellKnownDocument.JsonContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Content.Headers.ContentType?.CharSet);

        string body = await response.Content.ReadAsStringAsync(Ct);

        using JsonDocument document = JsonDocument.Parse(body);

        JsonElement statement = document.RootElement[0];

        Assert.Equal("sk.example.app", statement.GetProperty("target").GetProperty("package_name").GetString());

        JsonElement fingerprints = statement.GetProperty("target").GetProperty("sha256_cert_fingerprints");

        Assert.Equal(2, fingerprints.GetArrayLength());
        Assert.StartsWith("11:22:33", fingerprints[0].GetString(), StringComparison.Ordinal);

        // Android 15+ dynamic rules: the same exclusions as the iOS file, and only the keys Android
        // documents, because a field it does not accept makes it discard the whole rule set.
        JsonElement components = statement
            .GetProperty("relation_extensions")
            .GetProperty("delegate_permission/common.handle_all_urls")
            .GetProperty("dynamic_app_link_components");

        AssertExcludesThePlatformsOwnPaths(components);
        Assert.DoesNotContain("\"comment\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"caseSensitive\"", body, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task AssetLinks_OnADomainWithNoAndroidApp_Is404()
    {
        string host = TestSeed.UniqueHost("assetlinks-404");
        Guid tenantId = await TestSeed.TenantAsync(Database, "assetlinks-404", cancellationToken: Ct);
        _ = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AssetLinks}")),
            Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [RequiresDockerFact]
    public async Task WellKnownPaths_AreNeverAnsweredByTheSlugResolver()
    {
        // The prefix is reserved. A slug route that swallowed it would answer Apple with an HTML
        // 404 page, and the association would fail with no error anywhere.
        string host = TestSeed.UniqueHost("reserved");
        Guid tenantId = await TestSeed.TenantAsync(Database, "reserved", cancellationToken: Ct);
        _ = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AppleAppSiteAssociation}")),
            Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// The served rules keep an installed application off every path the edge or the control plane
    /// serves itself, and send everything else, which is a link, to it.
    /// </summary>
    private static void AssertExcludesThePlatformsOwnPaths(JsonElement components)
    {
        Assert.Equal(WellKnownBuilder.DefaultComponents.Count, components.GetArrayLength());

        var excluded = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < components.GetArrayLength() - 1; i++)
        {
            Assert.True(components[i].GetProperty("exclude").GetBoolean());

            if (components[i].TryGetProperty("/", out JsonElement path))
            {
                excluded.Add(path.GetString()!);
            }
        }

        Assert.Contains("/.well-known/*", excluded);
        Assert.Contains("/v1/*", excluded);
        Assert.Contains("/admin", excluded);
        Assert.Contains("/admin/*", excluded);
        Assert.Contains("/abuse-reports/*", excluded);
        Assert.Contains("/static/*", excluded);
        Assert.Contains("/*/qr", excluded);

        JsonElement last = components[components.GetArrayLength() - 1];

        Assert.Equal("/*", last.GetProperty("/").GetString());
        Assert.False(last.TryGetProperty("exclude", out _));
    }
}
