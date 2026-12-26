using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

using Kyberware.Control.Configuration;

namespace Kyberware.IntegrationTests.Control;

/// <summary>A client that sends a new <c>install_id</c> with each call has a limit too, and it cannot test slugs.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class ResolveLinkLimitTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task ANewInstallationForEachCall_DoesNotGetPastTheLimitOfTheNetwork()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);

        List<HttpStatusCode> answers = await AskAsync(client, key, 61, i => ($"https://{host}/campaign", $"install-{i}"));

        Assert.Equal(60, answers.Count(HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[^1]);
    }

    [RequiresDockerFact]
    public async Task ManyUnknownSlugs_CloseTheRouteForTheNetwork_AlsoForASlugThatExists()
    {
        // 60 / 30 = 2 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests],
            await AskAsync(client, key, 4, i => ($"https://{host}/{(i == 3 ? "campaign" : "guess-" + i)}", $"install-{i}")));
    }

    /// <summary>Each of these calls starts before the first one is charged, and still only ten of them get an answer.</summary>
    [RequiresDockerFact]
    public async Task UnknownSlugsAtTheSameTime_GetNoMoreAnswersThanOneAfterTheOther()
    {
        // 300 / 30 = 10 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 300);

        // The verification of a key takes much processor time, and the key is in the cache afterwards. Without this call,
        // a slow machine would verify it a hundred times, and Valkey would seem to hang.
        Assert.Equal([HttpStatusCode.OK], await AskAsync(client, key, 1, _ => ($"https://{host}/campaign", "install")));

        List<HttpStatusCode>[] answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(
            i => AskAsync(client, key, 1, _ => ($"https://{host}/guess-{i}", $"install-{i}"))));

        Assert.Equal(10, answers.Count(static answer => answer[0] == HttpStatusCode.OK));
        Assert.Equal(90, answers.Count(static answer => answer[0] == HttpStatusCode.TooManyRequests));
    }

    [RequiresDockerFact]
    public async Task ALinkThatExpired_AndTheHostOfSomebodyElse_AreNoGuess()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);

        List<HttpStatusCode> answers = await AskAsync(
            client, key, 20, i => (i % 2 == 0 ? $"https://{host}/old" : $"https://somebody-else.example.test/s{i}", $"install-{i}"));

        Assert.All(answers, static answer => Assert.Equal(HttpStatusCode.OK, answer));
    }

    private static async Task<List<HttpStatusCode>> AskAsync(
        HttpClient client, ControlCredentials key, int count, Func<int, (string Url, string InstallId)> call)
    {
        List<HttpStatusCode> answers = [];

        for (int i = 0; i < count; i++)
        {
            (string url, string installId) = call(i);
            using HttpResponseMessage response = await key.PostRawAsync(
                client, "/v1/resolve-link", $$"""{"url": "{{url}}", "install_id": "{{installId}}", "platform": "ios"}""", Ct);
            answers.Add(response.StatusCode);
        }

        return answers;
    }

    private async Task<(HttpClient Client, ControlCredentials Key, string Host)> SeedAsync(int limit)
    {
        string linkHost = TestSeed.UniqueHost("resolve-link");
        Guid tenantId = await TestSeed.TenantAsync(Database, "resolve-link", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, linkHost, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "campaign", "https://example.test/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "old", "https://example.test/", expiresAt: DateTimeOffset.UtcNow.AddDays(-1), cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
            settings["Kyberware:RateLimits:LinkResolvePerNetworkPerMinute"] = limit.ToString(CultureInfo.InvariantCulture));

        return (host.CreateDirectClient(), await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct), linkHost);
    }
}

file static class Answers
{
    public static int Count(this List<HttpStatusCode> answers, HttpStatusCode wanted) => answers.Count(answer => answer == wanted);
}
