using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;

namespace Kyberware.IntegrationTests.Control;

/// <summary>PostgreSQL cannot store U+0000. The request is wrong then and not the server.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class UnstorableTextTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task ATextWithTheCharacterZero_IsA400_OnEachRoute()
    {
        Fixture fixture = await SeedAsync();
        using HttpClient client = fixture.Host.CreateDirectClient();

        foreach ((ControlCredentials caller, string path, string? body, string? field) in ((ControlCredentials, string, string?, string?)[])
        [
            (fixture.Key, "/api/v1/api-keys", """{"name": "a\u0000b", "role": "viewer"}""", "name"),
            (fixture.Key, "/api/v1/api-keys", """{"name": "a\nb", "role": "viewer"}""", "name"),
            (fixture.Key, "/api/v1/links/templates", """{"name": "a\u0000b"}""", "name"),
            (fixture.Key, "/api/v1/links/templates", """{"name": "ok", "utm": {"source": "a\u0000b"}}""", null),
            (fixture.Key, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "https://example.com/", "title": "a\u0000b"}""", null),
            (fixture.Key, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": "https://example.com/", "tags": ["a\u0000b"]}""", null),
            (fixture.Key, "/api/v1/links?search=a%00b", null, null),
            (fixture.Key, "/api/v1/apps", """{"platform": "ios", "bundle_id": "com.example.zero", "team_id": "ABCDE12345", "store_id": "a\u0000b"}""", null),
            (fixture.SdkKey, "/v1/resolve", """{"install_id": "i-1", "platform": "ios", "app_version": "a\u0000b"}""", null),
            (fixture.SdkKey, "/v1/events", """{"install_id": "i-1", "platform": "ios", "app_version": "a\u0000b", "events": [{"type": "session"}]}""", null),
        ])
        {
            using HttpResponseMessage response = body is null
                ? await caller.GetAsync(client, path, Ct)
                : await caller.PostRawAsync(client, path, body, Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{path} {body}: {(int)response.StatusCode} {text}");
            using JsonDocument document = JsonDocument.Parse(text);
            Assert.Equal(ProblemCodes.ValidationFailed, document.RootElement.GetProperty("type").GetString());

            if (field is null)
            {
                Assert.Contains("U+0000", document.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(DisplayName.Rule, document.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
            }
        }

        Assert.Equal(
            "1 0 1 0",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                """
                SELECT concat_ws(' ',
                    (SELECT count(*) FROM api_keys),
                    (SELECT count(*) FROM links),
                    (SELECT count(*) FROM apps),
                    (SELECT count(*) FROM installs))
                """,
                cancellationToken: Ct));
    }

    /// <summary>
    /// The write of a batch fails as a whole, so one such event must not reach the database. An app that cuts a title itself
    /// can send half of an emoji. JSON can carry it as an escape, but no text can have it.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(@"\u0000")]
    [InlineData(@"\ud83d")]
    [InlineData(@"\ude00")]
    public async Task AnEventWithATextThatCannotBeStored_IsRejected_AndTheOthersOfItsBatchAreStored(string unstorable)
    {
        Fixture fixture = await SeedAsync();
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/events",
            $$$"""
            {
              "install_id": "i-1",
              "platform": "ios",
              "events": [
                {"type": "session"},
                null,
                {"type": "custom", "name": "a{{{unstorable}}}b"},
                {"type": "custom", "name": "c", "properties": {"k": "{{{unstorable}}}"}},
                {"type": "custom", "name": "c", "properties": {"{{{unstorable}}}": "v"}}
              ]
            }
            """,
            Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument counters = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            (1, 4), (counters.RootElement.GetProperty("accepted").GetInt32(), counters.RootElement.GetProperty("rejected").GetInt32()));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events", cancellationToken: Ct));
    }

    /// <summary>An SDK repeats a request after a 500, so a wrong list must not end in one.</summary>
    [RequiresDockerTheory]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task ABatchWithoutEvents_IsA400(string events)
    {
        Fixture fixture = await SeedAsync();
        using HttpClient client = fixture.Host.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client, "/v1/events", $$"""{"install_id": "i-1", "platform": "ios", "events": {{events}} }""", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// A text that is too long is cut. PostgreSQL cannot store half of a character, and the write of a batch fails as a
    /// whole.
    /// </summary>
    [RequiresDockerFact]
    public async Task ATextThatIsTooLong_IsNotCutInTheMiddleOfACharacter()
    {
        Fixture fixture = await SeedAsync();
        using HttpClient client = fixture.Host.CreateDirectClient();
        string version = new string('1', 63) + "\U0001F600";
        string name = new string('a', 127) + "\U0001F600";

        using HttpResponseMessage recorded = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/events",
            $$"""{"install_id": "i-1", "platform": "ios", "app_version": "{{version}}", "events": [{"type": "session"}, {"type": "custom", "name": "{{name}}"}]}""",
            Ct);
        using HttpResponseMessage resolved = await fixture.SdkKey.PostRawAsync(
            client, "/v1/resolve", $$"""{"install_id": "i-2", "platform": "ios", "app_version": "{{version}}"}""", Ct);

        Assert.Equal((HttpStatusCode.Accepted, HttpStatusCode.OK), (recorded.StatusCode, resolved.StatusCode));
        Assert.Equal(
            "63 63 127 2",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                """
                SELECT concat_ws(' ',
                    (SELECT string_agg(length(app_version)::text, ' ') FROM installs),
                    (SELECT max(length(event_name)) FROM sdk_events),
                    (SELECT count(*) FROM sdk_events))
                """,
                cancellationToken: Ct));
    }

    private async Task<Fixture> SeedAsync()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "zero", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("zero"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();

        return new Fixture(
            host,
            await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, KyberwareRoles.Owner, Ct),
            await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct),
            domainId);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host, ControlCredentials Key, ControlCredentials SdkKey, Guid DomainId);
}
