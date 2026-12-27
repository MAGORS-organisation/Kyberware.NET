using System.Reflection;

using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// Each <c>PATCH</c> has the same rule: an absent member does not change, <c>null</c> clears the member, and another value
/// replaces it. The bodies come from the routes, so a new route is in these tests without a change.
/// </summary>
[Collection(ControlApiTests.Name)]
public sealed class PatchContractTests(OpenApiDocumentFixture api)
{
    /// <summary>Members that say something about the request. The resource does not have them, so there is nothing to clear.</summary>
    private static readonly string[] NotInTheResource = ["UpdateLinkRequest.change_note"];

    [Fact]
    public void EachMember_TellsAbsentFromNull()
    {
        // With a plain type, the handler cannot see the difference, and null would be the same as "no change" again.
        string[] plain = [.. Members().Where(member => ValueOf(member.Property) is null).Select(member => member.Name)];

        Assert.True(
            plain.SequenceEqual(NotInTheResource, StringComparer.Ordinal),
            $"""
             These members of a PATCH body do not have the type Change<T>: {string.Join(", ", plain)}

             Only these members can have a different type: {string.Join(", ", NotInTheResource)}
             """);
    }

    [Fact]
    public void TheDocument_PermitsNull_WhereAMemberCanBeCleared()
    {
        List<string> different = [];

        foreach ((string name, PropertyInfo property, JsonNode? schema) in Members())
        {
            bool canBeCleared = NotInTheResource.Contains(name) || CanBeNull(property);

            if (PermitsNull(schema) != canBeCleared)
            {
                different.Add($"{name}: the document has {schema?.ToJsonString()}, the type has {(canBeCleared ? "null" : "no null")}");
            }
        }

        Assert.True(different.Count == 0, string.Join(Environment.NewLine, different));

        // The two kinds exist, also for an object, which the document shows in a different way.
        Assert.True(PermitsNull(SchemaOf("UpdateLinkRequest", "og")));
        Assert.True(PermitsNull(SchemaOf("UpdateDomainRequest", "default_og")));
        Assert.True(PermitsNull(SchemaOf("UpdateLinkRequest", "expires_at")));
        Assert.False(PermitsNull(SchemaOf("UpdateLinkRequest", "target_url")));
        Assert.False(PermitsNull(SchemaOf("UpdateLinkRequest", "is_active")));
    }

    /// <summary>The members of all bodies, with the name that a client sends.</summary>
    private (string Name, PropertyInfo Property, JsonNode? Schema)[] Members()
    {
        Type[] bodies =
        [
            .. from endpoint in api.Endpoints.OfType<RouteEndpoint>()
               where endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("PATCH") == true
               let body = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType
               where body != typeof(LinkTemplateRequest) // Its PATCH still replaces the full template.
               orderby body?.Name
               select body ?? throw new InvalidOperationException(endpoint + " has no body type."),
        ];

        Assert.True(bodies.Length > 3, "The control plane has a PATCH for each resource that can change.");

        return
        [
            .. from body in bodies
               from property in body.GetProperties()
               let member = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name)
               select (body.Name + "." + member, property, SchemaOf(body.Name, member)),
        ];
    }

    private JsonNode? SchemaOf(string body, string member) => api.Contract["schemas"]?[body]?["properties"]?[member];

    /// <summary>The type of the value in a <see cref="Change{T}"/>, or <see langword="null"/> for a member with a plain type.</summary>
    private static Type? ValueOf(PropertyInfo property) =>
        property.PropertyType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(Change<>)
            ? type.GetGenericArguments()[0]
            : null;

    private static bool CanBeNull(PropertyInfo property) =>
        ValueOf(property) is { IsValueType: true } value
            ? Nullable.GetUnderlyingType(value) is not null
            : new NullabilityInfoContext().Create(property).GenericTypeArguments is [{ WriteState: NullabilityState.Nullable }];

    private static bool PermitsNull(JsonNode? schema) =>
        (schema?["type"] as JsonArray ?? []).Any(type => type?.GetValue<string>() == "null")
        || (schema?["oneOf"] as JsonArray ?? []).Any(PermitsNull);
}
