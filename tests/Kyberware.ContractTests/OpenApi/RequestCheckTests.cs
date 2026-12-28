using Kyberware.ContractTests.Released;
using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// The control plane refuses a parameter and a member that the OpenAPI document does not have. These tests keep the check
/// and the document on the same names, for each route that exists and for each new one.
/// </summary>
[Collection(ControlApiTests.Name)]
public sealed class RequestCheckTests(OpenApiDocumentFixture api)
{
    private const string ManagementApi = "/api/v1/";

    [Fact]
    public void EachQueryParameterOfTheDocument_IsKnownToTheCheck()
    {
        string[] different =
        [
            .. from route in ManagementRoutes()
               let documented = QueryParametersOf(route.Operation).Order(StringComparer.Ordinal).ToArray()
               let known = new QueryRules(route.Endpoint).Names.Order(StringComparer.Ordinal).ToArray()
               where !documented.SequenceEqual(known, StringComparer.Ordinal)
               select $"{route.Name}: the document has [{string.Join(", ", documented)}], the check has [{string.Join(", ", known)}]",
        ];

        Assert.True(
            different.Length == 0,
            $"""
             The check of the query string and the OpenAPI document do not have the same parameters:

             {string.Join(Environment.NewLine, different)}

             The control plane refuses a parameter that the check does not know. Give each query parameter of the handler [FromQuery(Name = "…")], also one that the framework would find without it.
             """);
    }

    [Fact]
    public void EachQueryParameter_HasATypeThatTheCheckCanRead()
    {
        // For another type, a wrong value would reach the framework, and its error does not name the parameter.
        Type[] readable = [typeof(string), typeof(int), typeof(bool), typeof(Guid), typeof(DateTimeOffset)];

        string[] unreadable =
        [
            .. from route in ManagementRoutes()
               from parameter in route.Endpoint.Metadata.GetOrderedMetadata<IParameterBindingMetadata>()
               where parameter.ParameterInfo.GetCustomAttributes(inherit: true).OfType<IFromQueryMetadata>().Any()
               let type = parameter.ParameterInfo.ParameterType
               where !readable.Contains(Nullable.GetUnderlyingType(type) ?? type)
               select $"{route.Name}: {parameter.Name} ({type})",
        ];

        Assert.True(
            unreadable.Length == 0,
            $"QueryRules cannot check the values of these parameters. Teach it their type: {string.Join(", ", unreadable)}");
    }

    [Fact]
    public void TheFramework_NeedsNoQueryParameter()
    {
        // A handler parameter that cannot be null makes the framework refuse a request without it, with an error about the
        // body. A route that needs a parameter says so itself.
        Assert.Empty(
            from route in ManagementRoutes()
            from parameter in route.Endpoint.Metadata.GetOrderedMetadata<IParameterBindingMetadata>()
            where !parameter.IsOptional && parameter.ParameterInfo.GetCustomAttributes(inherit: true).OfType<IFromQueryMetadata>().Any()
            select $"{route.Name}: {parameter.Name}");
    }

    [Fact]
    public void AParameterThatARouteNeeds_IsRequiredInTheDocument()
    {
        // Without it, a generated client offers a call that always gets 400. A new parameter in this list breaks the clients of
        // its route.
        Assert.Equal(
            ["GetAnalyticsBreakdown: dimension"],
            from route in ManagementRoutes()
            from parameter in route.Operation["parameters"] as JsonArray ?? []
            where parameter?["in"]?.GetValue<string>() == "query" && parameter["required"]?.GetValue<bool>() == true
            select $"{route.Name}: {parameter["name"]}");
    }

    [Fact]
    public void EachListWithACursor_ChecksIt()
    {
        List<object> orders = [];

        foreach ((string name, RouteEndpoint endpoint, JsonObject operation) in ManagementRoutes())
        {
            if (!QueryParametersOf(operation).Contains("cursor"))
            {
                continue;
            }

            PagedListMetadata? list = endpoint.Metadata.GetMetadata<PagedListMetadata>();

            Assert.True(
                list is not null,
                $"{name} has a cursor, but the route does not say from which list. A wrong cursor would give 500. Add WithPaging with the order that the handler gives to ToPageAsync.");
            orders.Add(list.Order);
        }

        // Two lists with one order would accept the cursor of each other.
        Assert.Equal(13, orders.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(13, orders.Count);
    }

    [Fact]
    public void ThePageOfEachList_HasTheSameLimits()
    {
        foreach ((string name, RouteEndpoint endpoint, JsonObject operation) in ManagementRoutes())
        {
            if (endpoint.Metadata.GetMetadata<PagedListMetadata>() is null)
            {
                continue;
            }

            JsonNode? limit = (operation["parameters"] as JsonArray ?? [])
                .Single(parameter => parameter?["name"]?.GetValue<string>() == "limit")?["schema"];

            Assert.Equal(
                (name, 1, 200, 50),
                (name, limit?["minimum"]?.GetValue<int>(), limit?["maximum"]?.GetValue<int>(), limit?["default"]?.GetValue<int>()));
        }
    }

    [Fact]
    public void OnlyABodyOfTheManagementApi_IsClosed()
    {
        HashSet<string> answers = [];
        HashSet<string> openBodies = [];
        List<string> managementBodies = [];

        foreach ((string name, JsonObject operation) in OpenApiComparison.Operations(api.Document))
        {
            Reach(operation["responses"], answers);

            if (!name.Contains(" " + ManagementApi, StringComparison.Ordinal))
            {
                Reach(operation["requestBody"], openBodies);
            }
            else if (operation["requestBody"]?["content"] is JsonObject content)
            {
                managementBodies.AddRange(content.Select(media => NameOf(media.Value?["schema"]?["$ref"])));
            }
        }

        // A new release can add a member to an answer, and an app can be newer than the server.
        Assert.DoesNotContain(answers, IsClosed);
        Assert.DoesNotContain(openBodies, IsClosed);

        // A client reads in the document what the control plane does with an unknown member.
        Assert.NotEmpty(managementBodies);
        Assert.DoesNotContain(managementBodies, name => !IsClosed(name));
    }

    [Fact]
    public void EachTime_IsAString()
    {
        // The converter of the times hides the type from the generator.
        string[] times = [.. TimesIn(api.Document, string.Empty)];

        Assert.Contains("/components/schemas/LinkResponse/properties/created_at: string", times);
        Assert.Contains("/components/schemas/UpdateLinkRequest/properties/expires_at: null, string", times);
        Assert.DoesNotContain(
            times,
            time => !time.EndsWith(": string", StringComparison.Ordinal) && !time.EndsWith(": null, string", StringComparison.Ordinal));
    }

    private static IEnumerable<string> TimesIn(JsonNode? node, string path)
    {
        if (node is JsonObject schema && schema["format"] is JsonValue format && format.ToString() == "date-time")
        {
            IEnumerable<string> types = schema["type"] is JsonArray several
                ? several.Select(type => type?.GetValue<string>() ?? string.Empty)
                : [schema["type"]?.GetValue<string>() ?? "no type"];

            yield return path + ": " + string.Join(", ", types.Order(StringComparer.Ordinal));
        }

        IEnumerable<(string Name, JsonNode? Value)> children = node switch
        {
            JsonObject members => members.Select(member => (member.Key, member.Value)),
            JsonArray items => items.Select((item, index) => (index.ToString(CultureInfo.InvariantCulture), item)),
            _ => [],
        };

        foreach (string found in children.SelectMany(child => TimesIn(child.Value, path + "/" + child.Name)))
        {
            yield return found;
        }
    }

    /// <summary>The routes of the management API with their operation in the document. The name of the route joins the two.</summary>
    private IEnumerable<(string Name, RouteEndpoint Endpoint, JsonObject Operation)> ManagementRoutes()
    {
        Dictionary<string, RouteEndpoint> endpoints = api.Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith(ManagementApi, StringComparison.Ordinal) == true)
            .ToDictionary(endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint.ToString() ?? string.Empty);

        (string Name, JsonObject Operation)[] operations =
        [
            .. from path in api.Document["paths"] as JsonObject ?? []
               where path.Key.StartsWith(ManagementApi, StringComparison.Ordinal)
               from method in path.Value as JsonObject ?? []
               where method.Value is JsonObject
               select (method.Value?["operationId"]?.GetValue<string>() ?? path.Key, method.Value as JsonObject ?? []),
        ];

        Assert.Equal(endpoints.Keys.Order(StringComparer.Ordinal), operations.Select(operation => operation.Name).Order(StringComparer.Ordinal));

        return operations.Select(operation => (operation.Name, endpoints[operation.Name], operation.Operation));
    }

    private static IEnumerable<string> QueryParametersOf(JsonObject operation) =>
        from parameter in operation["parameters"] as JsonArray ?? []
        where parameter?["in"]?.GetValue<string>() == "query"
        select parameter["name"]?.GetValue<string>() ?? string.Empty;

    /// <summary>Collects the names of all schemas that a part of the document uses, also inside of each other.</summary>
    private void Reach(JsonNode? node, HashSet<string> names)
    {
        switch (node)
        {
            case JsonArray items:
                foreach (JsonNode? item in items)
                {
                    Reach(item, names);
                }

                break;

            case JsonObject members:
                foreach ((string member, JsonNode? value) in members)
                {
                    if (member == "$ref" && names.Add(NameOf(value)))
                    {
                        Reach(Target(value), names);
                    }
                    else
                    {
                        Reach(value, names);
                    }
                }

                break;
        }
    }

    private JsonNode? Target(JsonNode? reference) =>
        (reference?.GetValue<string>() ?? "#")[1..].Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Aggregate((JsonNode?)api.Document, (node, name) => node?[name]);

    private bool IsClosed(string schema) =>
        api.Schemas[schema]?["additionalProperties"] is JsonValue open && !open.GetValue<bool>();

    private static string NameOf(JsonNode? reference)
    {
        string text = reference?.GetValue<string>() ?? string.Empty;

        return text[(text.LastIndexOf('/') + 1)..];
    }
}
