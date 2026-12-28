namespace Kyberware.ContractTests.Released;

/// <summary>The comparison of two routes follows the rules of section 2 of <c>docs/api-stability.md</c>.</summary>
public sealed class OpenApiComparisonTests
{
    private const string Route =
        """
        {
          "operationId": "Change",
          "security": [{ "Key": ["things:write"] }],
          "x-minimum-role": "editor",
          "parameters": [
            { "name": "id", "in": "path", "required": true, "schema": { "type": "string" } },
            { "name": "note", "in": "query", "schema": { "type": "string" } }
          ],
          "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Change" } } } },
          "responses": {
            "200": {
              "headers": { "Age": { "required": true, "schema": { "type": "integer" } } },
              "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Thing" } }, "text/csv": { "schema": { "type": "string" } } }
            },
            "404": { "$ref": "#/components/responses/NotFound" }
          }
        }
        """;

    private static readonly string[] Roles = ["viewer", "editor", "owner"];

    /// <summary>The change of a route as "old => new", what the comparison says about it, and the name for the changelog.</summary>
    public static TheoryData<string, string, string> Changes => new()
    {
        { "\"operationId\": \"Change\" => \"operationId\": \"Update\"", "B", "POST /things/{id}" },
        { "\"operationId\": \"Change\" => \"operationId\": \"Change\", \"deprecated\": true", "c", "POST /things/{id}" },

        // The credential, the scope, the role, and the instance operator.
        { "[{ \"Key\": [\"things:write\"] }] => [{ \"Key\": [\"things:admin\"] }]", "B", "POST /things/{id}" },
        { "[{ \"Key\": [\"things:write\"] }] => [{ \"Key\": [\"things:write\"] }, { \"Other\": [] }]", "c", "POST /things/{id}" },
        { "[{ \"Key\": [\"things:write\"] }] => []", "c", "POST /things/{id}" },
        { "\"x-minimum-role\": \"editor\" => \"x-minimum-role\": \"owner\"", "B", "POST /things/{id}" },
        { "\"x-minimum-role\": \"editor\" => \"x-minimum-role\": \"viewer\"", "c", "POST /things/{id}" },
        { "\"x-minimum-role\": \"editor\" => \"x-minimum-role\": \"editor\", \"x-instance-operator\": true", "B", "POST /things/{id}" },

        // Parameters.
        { "\"name\": \"note\" => \"name\": \"remark\"", "B", "note" },
        { "\"in\": \"query\" => \"in\": \"query\", \"required\": true", "B", "note" },
        { "\"in\": \"query\" => \"in\": \"query\", \"deprecated\": true", "c", "note" },
        { "\"in\": \"query\", \"schema\": { \"type\": \"string\" } => \"in\": \"query\", \"schema\": { \"type\": \"string\", \"maxLength\": 5 }", "B", "note" },
        { "\"parameters\": [ => \"parameters\": [{ \"name\": \"more\", \"in\": \"query\", \"schema\": {} },", "c", "more" },
        { "\"parameters\": [ => \"parameters\": [{ \"name\": \"more\", \"in\": \"query\", \"required\": true, \"schema\": {} },", "B", "more" },

        // The body.
        { "\"requestBody\": { => \"requestBody\": { \"required\": true,", "B", "POST /things/{id}" },
        { "\"requestBody\": { \"content\": { \"application/json\" => \"requestBody\": { \"content\": { \"application/xml\"", "B", "application/json" },

        // The answers.
        { "\"404\": { \"$ref\": \"#/components/responses/NotFound\" } => \"410\": { \"$ref\": \"#/components/responses/NotFound\" }", "B", "404" },
        { "\"404\": => \"409\": { \"$ref\": \"#/components/responses/NotFound\" }, \"404\":", "c", "409" },
        { ", \"text/csv\": { \"schema\": { \"type\": \"string\" } } => ", "B", "text/csv" },
        { "\"text/csv\": => \"text/plain\": { \"schema\": { \"type\": \"string\" } }, \"text/csv\":", "c", "text/plain" },
        { "\"headers\": { \"Age\": { \"required\": true, \"schema\": { \"type\": \"integer\" } } }, => ", "B", "Age" },
        { "\"Age\": { \"required\": true, => \"Age\": {", "B", "Age" },
        { "\"Age\": { => \"ETag\": { \"schema\": { \"type\": \"string\" } }, \"Age\": {", "c", "ETag" },
        { "\"operationId\": \"Change\" => \"operationId\": \"Change\", \"summary\": \"Prose.\"", "-", "" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void AChangeOfARoute_IsJudged(string change, string expected, string name)
    {
        string[] parts = change.Split(" => ");
        string route = Route.Replace(parts[0], parts[1], StringComparison.Ordinal);
        Assert.NotEqual(Route, route);

        IReadOnlyList<ContractChange> changes = OpenApiComparison.Compare(Document(Route), Document(route), Roles);

        Assert.Equal(expected, changes.Count == 0 ? "-" : changes.Any(found => found.IsBreaking) ? "B" : "c");
        Assert.True(name.Length == 0 || changes.Any(found => found.Name == name), string.Join(Environment.NewLine, changes));
    }

    [Fact]
    public void ARoute_CanBeAdded_ButNotRemoved()
    {
        JsonObject one = Document(Route);
        JsonObject two = Document(Route);
        two["paths"]!["/things"] = JsonNode.Parse("""{"get":{"operationId":"List","responses":{}}}""");

        ContractChange added = Assert.Single(OpenApiComparison.Compare(one, two, Roles));
        ContractChange removed = Assert.Single(OpenApiComparison.Compare(two, one, Roles));

        Assert.Equal((false, "GET /things"), (added.IsBreaking, added.Name));
        Assert.Equal((true, "GET /things"), (removed.IsBreaking, removed.Name));
    }

    [Fact]
    public void AMember_IsJudgedInTheRequestAndInTheAnswer()
    {
        // The same member, new and required: nobody sends it yet, but each client can read it.
        JsonObject now = Document(Route);
        now["components"]!["schemas"] = JsonNode.Parse(
            """
            {
              "Change": { "properties": { "name": {}, "size": {} }, "required": ["size"] },
              "Thing": { "properties": { "name": {}, "size": {} }, "required": ["size"] }
            }
            """);

        Assert.Equal(
            ["Change (request).size: it is new and required.", "Thing (answer).size: it is new."],
            OpenApiComparison.Compare(Document(Route), now, Roles).OrderBy(change => change.Where, StringComparer.Ordinal).Select(change => change.ToString()));
    }

    [Fact]
    public void ACredential_ThatIsSentInADifferentWay_IsABreak()
    {
        JsonObject now = Document(Route);
        now["components"]!["securitySchemes"]!["Key"]!["name"] = "X-Other";

        Assert.True(Assert.Single(OpenApiComparison.Compare(Document(Route), now, Roles)) is { IsBreaking: true, Name: "Key" });
    }

    [Theory]
    [InlineData("\"in\": \"query\"", "\"in\": \"query\", \"style\": \"pipeDelimited\"")]
    [InlineData("\"operationId\"", "\"callbacks\": {}, \"operationId\"")]
    [InlineData("\"Age\": {", "\"Age\": { \"explode\": true,")]
    [InlineData("\"text/csv\": {", "\"text/csv\": { \"encoding\": {},")]
    public void APartWithoutARule_IsAnError(string was, string now) =>
        Assert.Throws<NotSupportedException>(() => OpenApiComparison.Compare(Document(Route), Document(Route.Replace(was, now, StringComparison.Ordinal)), Roles));

    private static JsonObject Document(string route) => JsonNode.Parse(
        $$"""
        {
          "openapi": "3.1.1",
          "paths": { "/things/{id}": { "post": {{route}} } },
          "components": {
            "schemas": { "Change": { "properties": { "name": {} } }, "Thing": { "properties": { "name": {} } } },
            "responses": { "NotFound": { "description": "It does not exist." } },
            "securitySchemes": { "Key": { "type": "apiKey", "in": "header", "name": "X-Key" } }
          }
        }
        """)!.AsObject();
}
