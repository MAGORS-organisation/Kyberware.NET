using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

using Kyberware.Edge.Configuration;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// The query parameters of the edge node, with each value that the last release had (<c>Contracts/released/edge.json</c>).
/// </summary>
/// <remarks>
/// A printed code and a link in a mail have these parameters for years. The contract tests compare the lists of the code with the
/// ones of the last release. These tests show what a visitor gets for each value.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class StableParametersTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task AQrCode_AcceptsEachValue_AndRefusesEachOther()
    {
        string host = TestSeed.UniqueHost("qr-values");
        _ = await TestSeed.DomainAsync(Database, await TestSeed.TenantAsync(Database, "qr-values", cancellationToken: Ct), host, cancellationToken: Ct);
        using HttpClient client = StartEdge().CreateDirectClient();
        string standard = await AnswerAsync(string.Empty);
        List<string> different = [];
        JsonArray parameters = DocumentedAnswers.ReleasedEdgeNode()["paths"]!["/{slug}/qr"]!["get"]!["parameters"]!.AsArray();

        Assert.StartsWith("200 image/svg+xml", standard, StringComparison.Ordinal);

        foreach (JsonNode parameter in parameters.Select(parameter => parameter!).Where(parameter => (string?)parameter["in"] == "query"))
        {
            string name = (string)parameter["name"]!;
            JsonNode facts = parameter["schema"]!;

            foreach (string value in (facts["enum"] as JsonArray ?? []).Select(value => (string)value!))
            {
                await ExpectAsync($"?{name}={value}", value == "png" ? "200 image/png" : "200 image/svg+xml");
            }

            await ExpectAsync($"?{name}=", standard);
            await ExpectAsync($"?{name}={facts["default"]}", standard);
            await ExpectAsync($"?{name}=no-such-value", "400 application/problem+json");
        }

        JsonNode size = parameters.Single(parameter => (string?)parameter!["name"] == "size")!["schema"]!;
        int least = (int)size["minimum"]!;
        int most = (int)size["maximum"]!;

        foreach ((string value, int width) in new (string, int)[]
        {
            (least.ToString(CultureInfo.InvariantCulture), least), ((least - 1).ToString(CultureInfo.InvariantCulture), least), ("-1", least),
            (most.ToString(CultureInfo.InvariantCulture), most), ((most + 1).ToString(CultureInfo.InvariantCulture), most), ("99999999999", most),
        })
        {
            Assert.Contains($"width=\"{width}\"", await AnswerAsync($"?size={value}"), StringComparison.Ordinal);
        }

        Assert.True(different.Count == 0, string.Join('\n', different));

        async Task ExpectAsync(string query, string expected)
        {
            string answer = await AnswerAsync(query);

            if (!answer.StartsWith(expected, StringComparison.Ordinal))
            {
                different.Add($"{query}: {answer[..Math.Min(answer.Length, 200)]}, not {expected[..Math.Min(expected.Length, 40)]}");
            }
        }

        async Task<string> AnswerAsync(string query)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri($"http://{host}/printed/qr{query}"), Ct);

            return $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {await response.Content.ReadAsStringAsync(Ct)}";
        }
    }

    [RequiresDockerFact]
    public async Task OnlyAVisitorWhoAgrees_TakesTheClickIdentifierAlong()
    {
        string host = TestSeed.UniqueHost("consent-values");
        Guid tenantId = await TestSeed.TenantAsync(Database, "consent-values", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "visit", "https://example.com/", cancellationToken: Ct);
        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();
        List<string> agreed = [];

        foreach ((string query, string? optOut) in new (string, string?)[]
        {
            ("dl_consent=all", null), ("dl_consent=analytics", null), ("dl_consent=none", null), ("dl_consent=x", null),
            ("gdpr=0", null), ("gdpr=1", null), ("dl_consent=all", "1"), ("gdpr=0", "1"), (string.Empty, null),
        })
        {
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"http://{host}/visit?{query}"));
            request.Headers.UserAgent.ParseAdd(UserAgents.IosSafari);

            if (optOut is not null)
            {
                request.Headers.Add("Sec-GPC", optOut);
            }

            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);

            if (response.Headers.Location!.Query.Contains("dl_cid=", StringComparison.Ordinal))
            {
                agreed.Add(query + optOut);
            }
        }

        Assert.Equal(["dl_consent=all", "gdpr=0"], agreed);
    }
}
