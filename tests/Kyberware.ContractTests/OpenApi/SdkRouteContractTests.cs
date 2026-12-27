using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// The path of a route says which credential it takes: an SDK key below <c>/v1</c>, and no SDK key anywhere else. Each
/// person can read the SDK key of an app, so only a route that is made for this may take it.
/// </summary>
[Collection(ControlApiTests.Name)]
public sealed class SdkRouteContractTests(OpenApiDocumentFixture api)
{
    [Fact]
    public void TheRoutesBelowV1_AreTheOnesForAnSdkKey_AndForAWebPage()
    {
        string[] below = PathsOf(route => route.RoutePattern.RawText?.StartsWith("/v1/", StringComparison.Ordinal) == true);

        Assert.NotEmpty(below);
        Assert.Equal(below, PathsOf(route => PoliciesOf(route).Contains(KyberwarePolicies.SdkIngest)));
        Assert.Equal(below, PathsOf(route => PoliciesOf(route) is [KyberwarePolicies.SdkIngest]));

        // A web page of each origin may call them. No other route answers a page of another origin.
        Assert.Equal(below, PathsOf(route => route.Metadata.GetMetadata<IEnableCorsAttribute>() is not null));
    }

    [Fact]
    public void AClaimCode_NeedsTheRightToWriteLinks_AndIsNotKeptForARepetition()
    {
        RouteEndpoint route = Assert.Single(
            api.Endpoints.OfType<RouteEndpoint>(),
            candidate => candidate.RoutePattern.RawText == "/api/v1/claim-codes");

        Assert.Equal([KyberwarePolicies.LinksWrite], PoliciesOf(route));

        // Only the answer has the code. A stored answer would put it into the database, next to its hash.
        Assert.Null(route.Metadata.GetMetadata<IdempotencyMetadata>());

        // The handler counts the codes of a tenant. The limit of the middleware would be a second one, which an operator that
        // raises ClaimCodeIssuePermitLimit does not expect.
        Assert.NotNull(route.Metadata.GetMetadata<DisableRateLimitingAttribute>());
    }

    private string[] PathsOf(Func<RouteEndpoint, bool> condition) =>
    [
        .. api.Endpoints
            .OfType<RouteEndpoint>()
            .Where(condition)
            .Select(route => route.RoutePattern.RawText ?? string.Empty)
            .Order(StringComparer.Ordinal),
    ];

    private static string?[] PoliciesOf(RouteEndpoint route) =>
        [.. route.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy)];
}
