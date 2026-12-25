using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// <c>PATCH /api/v1/tenants/me</c> as a tenant finds it: open to its owner, safe to repeat, and strict about what it
/// takes.
/// </summary>
[Collection(ControlApiTests.Name)]
public sealed class TenantSelfServiceContractTests(OpenApiDocumentFixture fixture)
{
    [Fact]
    public void PatchMe_CarriesItsPolicyAndIdempotency()
    {
        RouteEndpoint endpoint = Assert.Single(
            fixture.Endpoints.OfType<RouteEndpoint>(),
            candidate => candidate.RoutePattern.RawText == "/api/v1/tenants/me"
                         && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is ["PATCH"]);

        // One policy, and not the one that asks for the instance operator.
        Assert.Equal(
            [KyberwarePolicies.OwnTenantWrite],
            endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy));
        Assert.Equal(IdempotentReplay.StoredResponse, endpoint.Metadata.GetMetadata<IdempotencyMetadata>()?.Replay);
    }

    [Fact]
    public void TheBody_OffersOnlyNameAndConsentMode()
    {
        // The status stays with the operator, and nobody can change the slug. A client that sends another member
        // learns from the schema, and not from a change without an effect, that the server refuses it.
        JsonNode? body = fixture.Contract["operations"]?["PATCH /api/v1/tenants/me"]?["requestBody"]?["content"]?["application/json"];
        Assert.Equal("#/components/schemas/UpdateOwnTenantRequest", body?["$ref"]?.GetValue<string>());

        JsonNode? schema = fixture.Contract["schemas"]?["UpdateOwnTenantRequest"];
        Assert.Equal(["consent_mode", "name"], (schema?["properties"] as JsonObject ?? []).Select(property => property.Key));
        Assert.False(schema?["additionalProperties"]?.GetValue<bool>());
        Assert.Null(schema?["required"]);
    }
}
