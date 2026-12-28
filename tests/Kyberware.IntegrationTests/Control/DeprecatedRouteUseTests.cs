using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kyberware.IntegrationTests.Control;

/// <summary>What the clients and the operator of the real control plane see when a route is deprecated. None is now, so the test marks one.</summary>
public sealed class DeprecatedRouteUseTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task EachAnswer_HasTheHeader_AndTheLogNamesEachTenantOneTime()
    {
        using WarningLog log = new();
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(replaceServices: services => services
            .AddSingleton<MatcherPolicy, DeprecatedCampaigns>()
            .AddSingleton<ILoggerProvider>(log));
        using HttpClient client = control.CreateDefaultClient();
        ControlCredentials[] tenants =
        [
            await ControlCredentials.IssueApiKeyAsync(control, Database, await TestSeed.TenantAsync(Database, "first", cancellationToken: Ct), KyberwareRoles.Viewer, Ct),
            await ControlCredentials.IssueApiKeyAsync(control, Database, await TestSeed.TenantAsync(Database, "second", cancellationToken: Ct), KyberwareRoles.Viewer, Ct),
        ];

        foreach (ControlCredentials tenant in (IEnumerable<ControlCredentials>)[.. tenants, .. tenants])
        {
            using HttpResponseMessage answer = await tenant.GetAsync(client, "/api/v1/campaigns", Ct);
            AssertDeprecated(answer, HttpStatusCode.OK);
        }

        using HttpResponseMessage anonymous = await client.GetAsync(new Uri("/api/v1/campaigns", UriKind.Relative), Ct);
        AssertDeprecated(anonymous, HttpStatusCode.Unauthorized);

        using HttpResponseMessage current = await tenants[0].GetAsync(client, "/api/v1/links", Ct);
        Assert.False(current.Headers.Contains("Deprecation"));

        Assert.Equal(
            tenants.Select(tenant => $"The deprecated route GET /api/v1/campaigns is in use. Tenant: {tenant.TenantId}. The route works until the next major version. Use GET /api/v1/plans."),
            log.Lines.Where(line => line.StartsWith("The deprecated route", StringComparison.Ordinal)));
    }

    private static void AssertDeprecated(HttpResponseMessage answer, HttpStatusCode status)
    {
        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("@1801440000", Assert.Single(answer.Headers.GetValues("Deprecation")));
        Assert.Contains("rel=\"deprecation\"", Assert.Single(answer.Headers.GetValues("Link")), StringComparison.Ordinal);
    }

    /// <summary>Gives <c>GET /api/v1/campaigns</c> the metadata that <c>Deprecated(...)</c> gives a route.</summary>
    private sealed class DeprecatedCampaigns : MatcherPolicy, IEndpointSelectorPolicy
    {
        public override int Order => 0;

        public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) => endpoints.OfType<RouteEndpoint>().Any(IsList);

        public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Endpoint is RouteEndpoint route && IsList(route))
                {
                    candidates.ReplaceEndpoint(
                        i,
                        new RouteEndpoint(
                            route.RequestDelegate!,
                            route.RoutePattern,
                            route.Order,
                            new EndpointMetadataCollection([.. route.Metadata, new DeprecatedRoute(new DateOnly(2027, 2, 1), "GET /api/v1/plans")]),
                            route.DisplayName),
                        candidates[i].Values);
                }
            }

            return Task.CompletedTask;
        }

        private static bool IsList(RouteEndpoint route) =>
            route.RoutePattern.RawText?.TrimEnd('/') == "/api/v1/campaigns" && route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true;
    }
}
