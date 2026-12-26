using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The SDK routes store an installation only under an identifier that
/// <c>DELETE /api/v1/privacy/installs/{installId}</c> can erase.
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
    /// The router does not decode <c>%2F</c>, so it gives the route another identifier. An answer with zeros would say that
    /// nothing is stored about the person, although an older version stored such identifiers.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("a%2Fb")]
    [InlineData("a%2fb")]
    [InlineData("a%20b")]
    public async Task TheErasureOfAnIdentifierThatCannotBeErased_IsNoSuccess(string segment)
    {
        Fixture fixture = await SeedAsync(maxLength: 128);

        using HttpResponseMessage response = await EraseAsync(fixture, segment);

        await AssertRefusedAsync(response, InstallIdentifier.Rule(InstallIdentifier.MaxLength));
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
            host.CreateClient(),
            await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, KyberwareRoles.Owner, Ct),
            await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct));
    }

    private sealed record Fixture(HttpClient Client, ControlCredentials Key, ControlCredentials SdkKey);
}
