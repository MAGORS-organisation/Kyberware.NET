using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using Kyberware.Control.Configuration;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// An app can be newer than the server, so an SDK route ignores each member that it does not know. If it refused one, as
/// the management API does, each app with a newer SDK would lose its events.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class SdkUnknownMemberTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerTheory]
    [InlineData(
        "/v1/resolve",
        """{"install_id": "{install}", "platform": "ios", "signals": {"language": "sk"}, "consent": {"analytics": true, "attribution": true}}""",
        "200 matched=false")]
    [InlineData("/v1/resolve-link", """{"install_id": "{install}", "platform": "ios", "url": "https://{host}/campaign"}""", "200 matched=true")]
    [InlineData("/v1/events", """{"install_id": "{install}", "platform": "ios", "events": [{"type": "session"}, {"type": "session"}]}""", "202 accepted=2")]
    [InlineData(
        "/v1/login-hints",
        """{"login_key": "buyer", "url": "https://{host}/campaign", "consent": {"analytics": true, "attribution": true}}""",
        "202 accepted=true")]
    public async Task AMemberThatTheServerDoesNotKnow_ChangesNothing(string path, string body, string expected)
    {
        string linkHost = TestSeed.UniqueHost("sdk-members");
        Guid tenantId = await TestSeed.TenantAsync(Database, "sdk-members", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, linkHost, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "campaign", "https://example.test/campaign",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id1", "/promo"), cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        ControlCredentials key = await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct);
        using HttpClient client = host.CreateDirectClient();
        JsonNode known = JsonNode.Parse(body.Replace("{host}", linkHost, StringComparison.Ordinal))!;
        JsonNode newer = known.DeepClone();
        AddLaterMember(newer);

        Assert.Equal(expected, await AnswerAsync(known, "install-known"));
        Assert.Equal(expected, await AnswerAsync(newer, "install-newer"));

        async Task<string> AnswerAsync(JsonNode request, string install)
        {
            using HttpResponseMessage response = await key.PostRawAsync(
                client, path, request.ToJsonString().Replace("{install}", install, StringComparison.Ordinal), Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);
            (string name, JsonNode? value) = JsonNode.Parse(text)!.AsObject().First();

            return string.Create(CultureInfo.InvariantCulture, $"{(int)response.StatusCode} {name}={value?.ToJsonString()}");
        }
    }

    /// <summary>Adds a member to each object of a body.</summary>
    private static void AddLaterMember(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                foreach (JsonNode? item in items)
                {
                    AddLaterMember(item);
                }

                break;

            case JsonObject members:
                foreach (JsonNode? value in members.Select(member => member.Value).ToArray())
                {
                    AddLaterMember(value);
                }

                members["later_member"] = new JsonObject { ["added_in"] = "a later release" };
                break;

            default:
                break;
        }
    }
}
