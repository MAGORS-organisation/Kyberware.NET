using System.Text.RegularExpressions;

using Kyberware.ContractTests.Released;

using Xunit.Sdk;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>Keeps the published API on the conventions of <c>docs/api-stability.md</c>.</summary>
/// <remarks>
/// A route that follows the conventions needs no change here. A deviation fails, because after a release nobody can correct it
/// without a new major version.
/// </remarks>
[Collection(ControlApiTests.Name)]
public sealed partial class ApiConventionTests(OpenApiDocumentFixture api)
{
    /// <summary>The document with the conventions, relative to the repository root.</summary>
    private const string Conventions = "docs/api-stability.md";

    [Fact]
    public void Parameters_AreSnakeCase() =>
        AssertFollowed(
            ParametersNotInSnakeCase(api.Document),
            "The API has query or path parameters that are not in snake_case",
            "Rename them. A query parameter needs [FromQuery(Name = \"owner_id\")]. A path parameter needs {owner_id} in the route and [FromRoute(Name = \"owner_id\")] in the handler: with the new route alone, the handler reads a query parameter.");

    [Fact]
    public void Members_AreSnakeCase() =>
        AssertFollowed(
            MembersNotInSnakeCase(api.Document),
            "The API has members that are not in snake_case",
            "The serializer writes snake_case by itself, so look for a [JsonPropertyName] with a different name.");

    [Fact]
    public void Lists_AnswerWithAnObject() =>
        AssertFollowed(
            Lists(api.Document).Where(list => list.IsArray).Select(list => list.Operation),
            "The API has lists that answer with a bare array",
            "Answer with PagedResponse<T>: an array has no place for next_cursor.");

    [Fact]
    public void Lists_HaveLimitAndCursor() =>
        AssertFollowed(
            Lists(api.Document).Where(list => !list.IsPaged).Select(list => list.Operation),
            "The API has lists that do not say that there are more items",
            "Take [AsParameters] PageQuery in the handler, read the rows with ToPageAsync, and add WithPaging to the route, as the list of the domains does.");

    [Fact]
    public void ACampaign_HasOneName()
    {
        // A short link names it in campaign_id. Until 1.0.0-a3, its routes had a different name, so a client had to know
        // that both are the same resource.
        IReadOnlyCollection<string> operations = OpenApiComparison.Operations(api.Document).Keys;

        Assert.NotNull(api.Schemas["LinkResponse"]?["properties"]?["campaign_id"]);
        Assert.Contains("GET /api/v1/campaigns/{id}", operations);
        Assert.DoesNotContain(operations, operation => operation.Contains("template", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ProblemTypes_AreInTheCatalogue()
    {
        string source = Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Control");
        string separator = Path.DirectorySeparatorChar.ToString();
        IEnumerable<string> written =
            from file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            where !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
            from type in ProblemTypesIn(File.ReadAllText(file))
            select type;

        AssertFollowed(
            written.Where(type => !ProblemCodes.All.Contains(ProblemCodes.Base + type)),
            "The control plane writes problem types that are not in ProblemCodes.All, so the OpenAPI document does not name them",
            "Add a constant to ProblemCodes and to ProblemCodes.All, and use the constant.");
    }

    [Fact]
    public void ARouteThatFollowsTheConventions_NeedsNoChangeHere()
    {
        // The guard must not stand in the way of a new route, so the search is tested on its own.
        JsonObject document = Parse(
            """
            {
              "paths": {
                "/api/v1/widgets/{widget_id}/parts": {
                  "get": {
                    "parameters": [
                      { "name": "widget_id", "in": "path" },
                      { "name": "include_deleted", "in": "query" },
                      { "name": "limit", "in": "query" },
                      { "name": "cursor", "in": "query" }
                    ],
                    "responses": {
                      "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/PagedResponseOfPart" } } } }
                    }
                  },
                  "post": {
                    "parameters": [
                      { "name": "widget_id", "in": "path" },
                      { "name": "Idempotency-Key", "in": "header" }
                    ],
                    "responses": {
                      "201": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Part" } } } }
                    }
                  }
                },
                "/api/v1/widgets/{widget_id}": {
                  "get": {
                    "parameters": [{ "name": "widget_id", "in": "path" }],
                    "responses": {
                      "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Part" } } } }
                    }
                  }
                }
              },
              "components": {
                "schemas": {
                  "PagedResponseOfPart": {
                    "properties": {
                      "items": { "type": "array", "items": { "$ref": "#/components/schemas/Part" } },
                      "next_cursor": { "type": ["null", "string"] }
                    }
                  },
                  "Part": { "properties": { "id": { "type": "string" }, "sha256_hash": { "type": "string" } } }
                }
              }
            }
            """);

        Assert.Empty(ParametersNotInSnakeCase(document));
        Assert.Empty(MembersNotInSnakeCase(document));
        Assert.True(Assert.Single(Lists(document)) is { IsArray: false, IsPaged: true });
    }

    [Fact]
    public void ARouteThatDoesNot_IsFound()
    {
        JsonObject document = Parse(
            """
            {
              "paths": {
                "/api/v1/gadgets": {
                  "get": {
                    "parameters": [{ "name": "limit", "in": "query" }, { "name": "cursor", "in": "query" }],
                    "responses": {
                      "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/GadgetList" } } } }
                    }
                  }
                },
                "/api/v1/widgets/{widgetId}/parts": {
                  "get": {
                    "parameters": [{ "name": "widgetId", "in": "path" }, { "name": "OnlyNew", "in": "query" }],
                    "responses": {
                      "200": { "content": { "application/json": { "schema": { "type": "array", "items": { "type": "string" } } } } }
                    }
                  }
                }
              },
              "components": {
                "schemas": {
                  "GadgetList": { "properties": { "items": { "type": "array" }, "totalCount": { "type": "integer" } } }
                }
              }
            }
            """);

        Assert.Equal(
            ["GET /api/v1/widgets/{widgetId}/parts: widgetId", "GET /api/v1/widgets/{widgetId}/parts: OnlyNew"],
            ParametersNotInSnakeCase(document));
        Assert.Equal(["GadgetList.totalCount"], MembersNotInSnakeCase(document));
        Assert.Equal(
            [("GET /api/v1/gadgets", false, false), ("GET /api/v1/widgets/{widgetId}/parts", true, false)],
            Lists(document));
    }

    [Theory]
    [InlineData("ProblemCodes.Base + \"widget-gone\"")]
    [InlineData("$\"{ProblemCodes.Base}widget-gone\"")]
    [InlineData("string.Concat(ProblemCodes.Base, \"widget-gone\")")]
    [InlineData("\"https://kyberware.net/problems/widget-gone\"")]
    public void AProblemTypeWithoutAConstant_IsFound(string code) =>
        Assert.Equal(["widget-gone"], ProblemTypesIn(code));

    [Fact]
    public void AFailure_NamesTheDeviation_AndSaysWhatToDo()
    {
        string message = Assert.ThrowsAny<XunitException>(() =>
            AssertFollowed(["GET /api/v1/widgets: ownerId"], "The API has a wrong name", "Rename it.")).Message;

        Assert.Contains("The API has a wrong name", message, StringComparison.Ordinal);
        Assert.Contains("  GET /api/v1/widgets: ownerId", message, StringComparison.Ordinal);
        Assert.Contains("Rename it.", message, StringComparison.Ordinal);
        Assert.Contains(Conventions, message, StringComparison.Ordinal);
    }

    /// <summary>Fails for each deviation of the API, and says what to do.</summary>
    /// <param name="found">The deviations of the API.</param>
    /// <param name="deviation">What is wrong, as the start of a sentence.</param>
    /// <param name="correction">How to follow the convention.</param>
    private static void AssertFollowed(IEnumerable<string> found, string deviation, string correction)
    {
        string[] deviations = [.. found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        Assert.True(
            deviations.Length == 0,
            $"""
             {deviation}:

             {Lines(deviations)}

             {correction} The conventions are in section 3 of {Conventions}.
             """);
    }

    private static JsonObject Parse(string document) => JsonNode.Parse(document)!.AsObject();

    private static string Lines(IEnumerable<string> entries) =>
        string.Join(Environment.NewLine, entries.Select(entry => "  " + entry));

    /// <summary>The problem types that a source file writes without a constant of <see cref="ProblemCodes"/>.</summary>
    private static IEnumerable<string> ProblemTypesIn(string source) =>
        LiteralProblemType().Matches(source).Select(match => match.Groups[1].Value);

    /// <summary>The query and path parameters. A header has the usual form of HTTP, for example <c>Idempotency-Key</c>.</summary>
    private static IEnumerable<string> ParametersNotInSnakeCase(JsonObject document) =>
        from operation in OpenApiComparison.Operations(document)
        from parameter in operation.Value["parameters"] as JsonArray ?? []
        let name = (string?)parameter["name"]
        where (string?)parameter["in"] is "query" or "path" && !SnakeCase().IsMatch(name)
        select operation.Key + ": " + name;

    private static IEnumerable<string> MembersNotInSnakeCase(JsonObject document) =>
        from schema in document["components"]?["schemas"] as JsonObject ?? []
        from member in schema.Value?["properties"] as JsonObject ?? []
        where !SnakeCase().IsMatch(member.Key)
        select schema.Key + "." + member.Key;

    /// <summary>The <c>GET</c> operations that answer with an array, or with an object that has <c>items</c>.</summary>
    /// <param name="document">An OpenAPI document.</param>
    /// <returns>The operation, whether it answers with a bare array, and whether a client can read all items page by page.</returns>
    private static IEnumerable<(string Operation, bool IsArray, bool IsPaged)> Lists(JsonObject document)
    {
        foreach ((string operation, JsonObject node) in OpenApiComparison.Operations(document))
        {
            JsonNode? answer = node["responses"]?["200"]?["content"]?["application/json"]?["schema"];

            if ((string?)answer?["$ref"] is { } pointer)
            {
                answer = document["components"]?["schemas"]?[pointer.Split('/')[^1]];
            }

            bool isArray = answer?["items"] is not null;
            JsonObject members = answer?["properties"] as JsonObject ?? [];

            if (operation.StartsWith("GET ", StringComparison.Ordinal) && (isArray || members.ContainsKey("items")))
            {
                string?[] parameters = [.. (node["parameters"] as JsonArray ?? []).Select(parameter => (string?)parameter!["name"])];

                yield return (operation, isArray, parameters.Contains("limit") && parameters.Contains("cursor") && members.ContainsKey("next_cursor"));
            }
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SnakeCase();

    [GeneratedRegex("""(?:ProblemCodes\.Base\s*[+,]\s*\$?"|ProblemCodes\.Base\}|kyberware\.net/problems/)([a-z0-9-]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralProblemType();
}
