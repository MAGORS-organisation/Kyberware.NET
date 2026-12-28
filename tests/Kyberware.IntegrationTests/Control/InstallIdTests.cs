using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The SDK routes store an installation only under an identifier that
/// <c>DELETE /api/v1/privacy/installs/{install_id}</c> can erase.
/// </summary>
/// <remarks>
/// There, the identifier is a part of the URL path, and the web server decides what arrives of it. So these tests use Kestrel
/// and not the test server.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class InstallIdTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerTheory]
    [InlineData("a b")]
    [InlineData(" a")]
    [InlineData("a\tb")]
    [InlineData("a\0b")]
    [InlineData("a/b")]
    [InlineData("/")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task AnIdentifierThatCannotBeErased_IsNotStored(string installId)
    {
        Fixture fixture = await SeedAsync(maxLength: 128);

        foreach ((string path, string rest) in ((string, string)[])
        [
            ("/v1/resolve", string.Empty),
            ("/v1/events", """, "events": [{"type": "session"}]"""),
            ("/v1/resolve-link", """, "url": "https://go.example.test/campaign" """),
        ])
        {
            using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
                fixture.Client, path, $$"""{"install_id": {{JsonSerializer.Serialize(installId)}}, "platform": "ios"{{rest}}}""", Ct);

            await AssertRefusedAsync(response, InstallIdentifier.Rule(128));
        }

        Assert.Equal(0L, await InstallationsAsync());
    }

    [RequiresDockerTheory]
    [InlineData("3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13", 1)]
    [InlineData("a%2Fb", 1)]
    [InlineData("a%b?c#d+e&f;g\\h", 1)]
    [InlineData("...", 1)]
    [InlineData("caf\u00E9:\U0001F600", 1)]
    [InlineData("x", InstallIdentifier.MaxLength)]
    public async Task AnIdentifierThatIsStored_CanBeErased(string part, int times)
    {
        Fixture fixture = await SeedAsync(InstallIdentifier.MaxLength);
        string installId = string.Concat(Enumerable.Repeat(part, times));

        using (HttpResponseMessage stored = await fixture.SdkKey.PostRawAsync(
            fixture.Client,
            "/v1/events",
            $$"""{"install_id": {{JsonSerializer.Serialize(installId)}}, "platform": "ios", "events": [{"type": "session"}]}""",
            Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, stored.StatusCode);
        }

        Assert.Equal(1L, await InstallationsAsync());

        using HttpResponseMessage erased = await EraseAsync(fixture, Uri.EscapeDataString(installId));
        using JsonDocument counters = JsonDocument.Parse(await erased.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, erased.StatusCode);
        Assert.Equal(1, counters.RootElement.GetProperty("erased_installs").GetInt32());
        Assert.Equal(0L, await InstallationsAsync());
    }

    /// <summary>
    /// The router does not decode <c>%2F</c>, so it gives the route another identifier. An identifier without the white space
    /// at its ends is another one too. An answer with zeros would say that nothing is stored about the person, although an
    /// older version stored such identifiers.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("a%2Fb")]
    [InlineData("a%2fb")]
    [InlineData("a%20b")]
    [InlineData("%20a")]
    [InlineData("a%0A")]
    [InlineData("%C2%A0a")]
    public async Task TheErasureOfAnIdentifierThatCannotBeErased_IsNoSuccess(string segment)
    {
        Fixture fixture = await SeedAsync(maxLength: 128);

        using HttpResponseMessage response = await EraseAsync(fixture, segment);

        await AssertRefusedAsync(response, InstallIdentifier.Rule(InstallIdentifier.MaxLength));
    }

    /// <summary>
    /// The operator erases an identifier of an older version with the two statements of README.md, "Erase an Old Installation
    /// ID". The first one must list exactly the identifiers that the route refuses.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnOldIdentifier_IsFoundAndErased_WithTheStatementsOfTheReadme()
    {
        string[] refused =
        [
            "old\n", " old", "o/d", ".", "..", "o\u0001d", "o\u001Fd", "o\u007Fd", "o\u0085d", "\u00A0old", "o\u1680d", "o\u2000d",
            "o\u200Ad", "o\u2028d", "o\u2029d", "o\u202Fd", "o\u205Fd", "old\u3000",
        ];
        string[] usable = ["3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13", "...", "~", "o\\u0020d", "o\u00A1d", "o\u200Bd", "o\u2027d", "caf\u00E9:\U0001F600"];
        Assert.All(refused, static installId => Assert.False(InstallIdentifier.IsUsable(installId, InstallIdentifier.MaxLength)));
        Assert.All(usable, static installId => Assert.True(InstallIdentifier.IsUsable(installId, InstallIdentifier.MaxLength)));
        Guid tenantId = await SeedOldAsync("old-one", [.. refused, .. usable]);
        Guid otherTenantId = await SeedOldAsync("old-two", refused);
        (string find, string erase) = await StatementsOfTheReadmeAsync();

        IReadOnlyList<string> found = await Sql.StringsAsync(
            Database.DataSource, $"SELECT old.install_id #>> '{{}}' FROM ({find}) AS old WHERE old.tenant_id = $1", [tenantId], Ct);
        Assert.Equal(refused.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));

        Guid row = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "SELECT id FROM installs WHERE tenant_id = $1 AND install_id = $2", [tenantId, "old\n"], Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, erase.Replace("<id>", row.ToString(), StringComparison.Ordinal), cancellationToken: Ct);

        int rest = refused.Length + usable.Length - 1;
        int all = refused.Length;
        Assert.Equal($"{rest} {rest} {rest} {rest}", await CountOldAsync(tenantId));
        Assert.Equal($"{all} {all} {all} {all}", await CountOldAsync(otherTenantId));
    }

    /// <summary>The installations, the attributions, the events, and the webhook deliveries that still have an identifier.</summary>
    private Task<string?> CountOldAsync(Guid tenantId) => Sql.ScalarAsync<string>(
        Database.DataSource,
        """
        SELECT concat_ws(' ',
            (SELECT count(*) FROM installs WHERE tenant_id = $1),
            (SELECT count(*) FROM attributions WHERE tenant_id = $1),
            (SELECT count(*) FROM sdk_events WHERE tenant_id = $1),
            (SELECT count(*) FROM webhook_deliveries WHERE tenant_id = $1 AND payload->'data'->>'install_id' <> '[erased]'))
        """,
        [tenantId],
        Ct);

    /// <summary>Stores installations as an older version did, each with an attribution, an event, and a webhook delivery.</summary>
    private async Task<Guid> SeedOldAsync(string tenant, string[] installIds)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, tenant, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(tenant), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "android", "com.example.app", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            WITH seen AS (SELECT unnest($3::text[]) AS install_id),
                 stored AS (
                     INSERT INTO installs (tenant_id, app_id, install_id, first_open_at, platform)
                     SELECT $1, $2, install_id, now(), 'android' FROM seen RETURNING id),
                 matched AS (
                     INSERT INTO attributions (tenant_id, install_id, match_type, confidence, matched_at)
                     SELECT $1, id, 'none', 0, now() FROM stored),
                 reported AS (
                     INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type)
                     SELECT now(), $1, $2, install_id, 'session' FROM seen),
                 hook AS (
                     INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
                     VALUES ($1, 'https://hooks.example.test/', '\x07', ARRAY['attribution.created']) RETURNING id)
            INSERT INTO webhook_deliveries (tenant_id, subscription_id, event_type, payload)
            SELECT $1, hook.id, 'attribution.created', jsonb_build_object('data', jsonb_build_object('install_id', install_id))
            FROM seen, hook
            """,
            [tenantId, appId, installIds],
            Ct);

        return tenantId;
    }

    private static async Task<(string Find, string Erase)> StatementsOfTheReadmeAsync()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);

        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Kyberware.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        string readme = await File.ReadAllTextAsync(Path.Combine(root.FullName, "README.md"), Ct);
        Match section = Regex.Match(readme, "### Erase an Old Installation ID.*?```sql(?<find>.*?);\\s*```.*?```sql(?<erase>.*?)```", RegexOptions.Singleline);
        Assert.True(section.Success);

        return (section.Groups["find"].Value, section.Groups["erase"].Value);
    }

    private static Task<HttpResponseMessage> EraseAsync(Fixture fixture, string segment) =>
        fixture.Key.DeleteAsync(fixture.Client, "/api/v1/privacy/installs/" + segment, Ct);

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string rule)
    {
        string text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");

        using JsonDocument problem = JsonDocument.Parse(text);
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(rule, problem.RootElement.GetProperty("detail").GetString());
    }

    private Task<long> InstallationsAsync() =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM installs", cancellationToken: Ct);

    private async Task<Fixture> SeedAsync(int maxLength)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "install-id", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("install-id"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
            settings["Kyberware:Attribution:MaxInstallIdLength"] = maxLength.ToString(CultureInfo.InvariantCulture));
        host.UseKestrel(port: 0);
        host.StartServer();

        return new Fixture(
            host.CreateDirectClient(),
            await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, KyberwareRoles.Owner, Ct),
            await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct));
    }

    private sealed record Fixture(HttpClient Client, ControlCredentials Key, ControlCredentials SdkKey);
}
