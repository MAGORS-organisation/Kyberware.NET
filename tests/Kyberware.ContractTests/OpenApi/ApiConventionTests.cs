using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using Xunit.Sdk;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>
/// Keeps the published API on the conventions of <c>docs/api-stability.md</c>, except where that document plans the
/// change for <c>1.0.0-b1</c>.
/// </summary>
/// <remarks>
/// A route that follows the conventions needs no change here. Each list below holds the deviations that exist today and
/// are planned. A new deviation fails, because after the freeze it could not be corrected any more. A corrected one fails
/// too, until it leaves the list and the document, so that both stay true. The freeze is possible when every list is
/// empty.
/// </remarks>
[Collection(ControlApiTests.Name)]
public sealed partial class ApiConventionTests(OpenApiDocumentFixture api)
{
    /// <summary>The document with the conventions and the planned changes, relative to the repository root.</summary>
    private const string PlanPath = "docs/api-stability.md";

    /// <summary>Query and path parameters that are not in snake_case (planned change 1).</summary>
    private static readonly string[] PlannedParameterNames =
    [
        "DELETE /api/v1/apps/{id}/sdk-keys/{keyId}: keyId",
        "DELETE /api/v1/privacy/installs/{installId}: installId",
        "GET /api/v1/analytics/stream: intervalSeconds",
        "GET /api/v1/api-keys: includeRevoked",
        "GET /api/v1/links: campaignId",
        "GET /api/v1/links: domainId",
        "GET /api/v1/links: includeArchived",
        "GET /api/v1/links: isActive",
        "GET /api/v1/tenants: includeDeleted",
        "GET /api/v1/webhooks/deliveries: includePayload",
        "GET /api/v1/webhooks/deliveries: subscriptionId",
        "GET /api/v1/webhooks: onlyActive",
        "POST /api/v1/admin/abuse-reports/{reportId}/decision: reportId",
        "POST /api/v1/admin/links/{linkId}/quarantine/release: linkId",
        "POST /api/v1/admin/links/{linkId}/quarantine: linkId",
        "POST /api/v1/webhooks/deliveries/replay-dead: subscriptionId",
    ];

    /// <summary>Members that are not in snake_case. There is none.</summary>
    private static readonly string[] PlannedMemberNames = [];

    /// <summary>Lists that answer with a bare array (planned change 3).</summary>
    private static readonly string[] PlannedArrays =
    [
        "GET /api/v1/webhooks",
        "GET /api/v1/webhooks/deliveries",
    ];

    /// <summary>Lists without <c>limit</c>, <c>cursor</c> or <c>next_cursor</c> (planned change 4).</summary>
    private static readonly string[] PlannedListsWithoutPaging =
    [
        "GET /api/v1/abuse-reports",
        "GET /api/v1/admin/abuse-reports",
        "GET /api/v1/api-keys",
        "GET /api/v1/apps",
        "GET /api/v1/apps/{id}/sdk-keys",
        "GET /api/v1/domains",
        "GET /api/v1/domains/{id}/verifications",
        "GET /api/v1/links/templates",
        "GET /api/v1/links/{id}/versions",
        "GET /api/v1/tenants",
        "GET /api/v1/webhooks",
        "GET /api/v1/webhooks/deliveries",
    ];

    /// <summary>Problem types that the control plane writes outside <see cref="ProblemCodes.All"/> (planned change 6).</summary>
    private static readonly string[] PlannedProblemTypes =
    [
        "not-found",
        "payload-too-large",
        "single-tenant-limit",
        "tenant-slug-taken",
        "too-many-streams",
    ];

    [Fact]
    public void Parameters_AreSnakeCase_ExceptThePlannedOnes() =>
        AssertFollowed(
            PlannedParameterNames,
            ParametersNotInSnakeCase(api.Contract),
            "The API has query or path parameters that are not in snake_case",
            "Rename them. A query parameter needs [FromQuery(Name = \"owner_id\")]. A path parameter needs {owner_id} in the route and [FromRoute(Name = \"owner_id\")] in the handler: with the new route alone, the handler reads a query parameter.");

    [Fact]
    public void Members_AreSnakeCase() =>
        AssertFollowed(
            PlannedMemberNames,
            MembersNotInSnakeCase(api.Contract),
            "The API has members that are not in snake_case",
            "The serializer writes snake_case by itself, so look for a [JsonPropertyName] with a different name.");

    [Fact]
    public void Lists_AnswerWithAnObject_ExceptThePlannedOnes() =>
        AssertFollowed(
            PlannedArrays,
            Lists(api.Contract).Where(list => list.IsArray).Select(list => list.Operation),
            "The API has lists that answer with a bare array",
            "Answer with PagedResponse<T>: an array has no place for next_cursor.");

    [Fact]
    public void Lists_HaveLimitAndCursor_ExceptThePlannedOnes() =>
        AssertFollowed(
            PlannedListsWithoutPaging,
            Lists(api.Contract).Where(list => !list.IsPaged).Select(list => list.Operation),
            "The API has lists that do not say that there are more items",
            "Add the query parameters limit and cursor, and set next_cursor in PagedResponse<T>, as ListLinks does.");

    [Fact]
    public void ProblemTypes_AreInTheCatalogue_ExceptThePlannedOnes()
    {
        string source = Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Control");
        string separator = Path.DirectorySeparatorChar.ToString();
        IEnumerable<string> written =
            from file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            where !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
            from type in ProblemTypesIn(File.ReadAllText(file))
            select type;

        AssertFollowed(
            PlannedProblemTypes,
            written.Where(type => !ProblemCodes.All.Contains(ProblemCodes.Base + type)),
            "The control plane writes problem types that are not in ProblemCodes.All, so the OpenAPI document does not name them",
            "Add a constant to ProblemCodes and to ProblemCodes.All, and use the constant.");
    }

    [Fact]
    public void ThePlan_NamesEveryDeviation()
    {
        string plan = File.ReadAllText(Path.Combine(RepositoryLayout.Root, PlanPath));
        IEnumerable<string> names =
        [
            .. PlannedParameterNames.Select(NameOfParameter),
            .. PlannedMemberNames,
            .. PlannedArrays,
            .. PlannedListsWithoutPaging,
            .. PlannedProblemTypes,
        ];

        string[] missing =
            [.. names.Distinct(StringComparer.Ordinal).Where(name => !plan.Contains("`" + name + "`", StringComparison.Ordinal))];

        Assert.True(
            missing.Length == 0,
            $"""
             {PlanPath} does not name these deviations, although the lists in this test plan them:

             {Lines(missing)}

             Describe the change in section 4 of the document, and write the name in backticks. A client reads there what will change.
             """);
    }

    [Theory]
    [InlineData(1, nameof(PlannedParameterNames), "^[a-z]+([A-Z][a-z]*)+$")]
    [InlineData(3, nameof(PlannedArrays), "^GET /")]
    [InlineData(4, nameof(PlannedListsWithoutPaging), "^GET /")]
    [InlineData(6, nameof(PlannedProblemTypes), "^[a-z]+(-[a-z]+)+$")]
    public void ThePlan_NamesNoDeviationThatIsCorrected(int change, string list, string form)
    {
        string[] planned = list switch
        {
            nameof(PlannedParameterNames) => [.. PlannedParameterNames.Select(NameOfParameter)],
            nameof(PlannedArrays) => PlannedArrays,
            nameof(PlannedListsWithoutPaging) => PlannedListsWithoutPaging,
            _ => PlannedProblemTypes,
        };

        // A type of the catalogue is not a deviation. The text can name one to explain the others.
        string[] named =
        [
            .. from name in NamesInColumnNow(change)
               where Regex.IsMatch(name, form, RegexOptions.CultureInvariant)
               where !ProblemCodes.All.Contains(ProblemCodes.Base + name)
               select name,
        ];
        string[] corrected = [.. named.Except(planned, StringComparer.Ordinal)];

        Assert.True(
            named.Length > 0 || planned.Length == 0,
            $"Section 4 of {PlanPath} has no change {change} with the deviations of {list} in this test. A change keeps its number until it is removed.");
        Assert.True(
            corrected.Length == 0,
            $"""
             Change {change} in section 4 of {PlanPath} names these deviations, but {list} in this test does not:

             {Lines(corrected)}

             If the API does not have them any more, remove them from the column "Now" of this change. Remove the whole change when it names no deviation. The other changes keep their numbers.
             """);
    }

    [Fact]
    public void ARouteThatFollowsTheConventions_NeedsNoChangeHere()
    {
        // The guard must not stand in the way of a new route, so the search is tested on its own.
        JsonObject contract = Contract(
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

        Assert.Empty(ParametersNotInSnakeCase(contract));
        Assert.Empty(MembersNotInSnakeCase(contract));
        Assert.True(Assert.Single(Lists(contract)) is { IsArray: false, IsPaged: true });
    }

    [Fact]
    public void ARouteThatDoesNot_IsFound()
    {
        JsonObject contract = Contract(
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
            ["GET /api/v1/widgets/{widgetId}/parts: OnlyNew", "GET /api/v1/widgets/{widgetId}/parts: widgetId"],
            ParametersNotInSnakeCase(contract));
        Assert.Equal(["GadgetList.totalCount"], MembersNotInSnakeCase(contract));
        Assert.Equal(
            [("GET /api/v1/gadgets", false, false), ("GET /api/v1/widgets/{widgetId}/parts", true, false)],
            Lists(contract));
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
        string[] plannedNames = ["GET /api/v1/gadgets: ownerId"];

        string added = Assert.ThrowsAny<XunitException>(() => AssertFollowed(
            plannedNames,
            ["GET /api/v1/gadgets: ownerId", "GET /api/v1/widgets: ownerId"],
            "The API has a wrong name",
            "Rename it.")).Message;

        Assert.Contains("The API has a wrong name", added, StringComparison.Ordinal);
        Assert.Contains("  GET /api/v1/widgets: ownerId", added, StringComparison.Ordinal);
        Assert.DoesNotContain("GET /api/v1/gadgets", added, StringComparison.Ordinal);
        Assert.Contains("Rename it.", added, StringComparison.Ordinal);
        Assert.Contains(nameof(plannedNames), added, StringComparison.Ordinal);
        Assert.Contains(PlanPath, added, StringComparison.Ordinal);

        string corrected = Assert.ThrowsAny<XunitException>(() => AssertFollowed(plannedNames, [], "", "")).Message;

        Assert.Contains("  GET /api/v1/gadgets: ownerId", corrected, StringComparison.Ordinal);
        Assert.Contains(nameof(plannedNames), corrected, StringComparison.Ordinal);
        Assert.Contains(PlanPath, corrected, StringComparison.Ordinal);
    }

    /// <summary>Compares the deviations of the API with the planned ones and says what to do about a difference.</summary>
    /// <param name="planned">The deviations that the document plans.</param>
    /// <param name="found">The deviations of the API.</param>
    /// <param name="deviation">What is wrong, as the start of a sentence.</param>
    /// <param name="correction">How to follow the convention.</param>
    /// <param name="list">The name of the list with the planned deviations; the compiler supplies it.</param>
    private static void AssertFollowed(
        string[] planned,
        IEnumerable<string> found,
        string deviation,
        string correction,
        [CallerArgumentExpression(nameof(planned))] string list = "")
    {
        string[] deviations = [.. found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        string[] added = [.. deviations.Except(planned, StringComparer.Ordinal)];
        string[] corrected = [.. planned.Except(deviations, StringComparer.Ordinal)];

        Assert.True(
            added.Length == 0,
            $"""
             {deviation}:

             {Lines(added)}

             {correction} The conventions are in section 3 of {PlanPath}.

             Correct it now, because after 1.0.0-b1 a correction breaks the clients. Only if it must wait until 1.0.0-b1, plan it: add the lines above to {list} in this test, and describe the change in section 4 of {PlanPath}.
             """);
        Assert.True(
            corrected.Length == 0,
            $"""
             The API does not have these planned deviations any more:

             {Lines(corrected)}

             Remove them from {list} in this test, and from section 4 of {PlanPath}. If a client must change something, say it in CHANGELOG.md.
             """);
    }

    private static string Lines(IEnumerable<string> entries) =>
        string.Join(Environment.NewLine, entries.Select(entry => "  " + entry));

    /// <summary>The parameter in an entry of <see cref="PlannedParameterNames"/>.</summary>
    private static string NameOfParameter(string entry) => entry[(entry.LastIndexOf(' ') + 1)..];

    /// <summary>The names in backticks in the column "Now" of a planned change, or none when the document has no such change.</summary>
    private static IEnumerable<string> NamesInColumnNow(int change)
    {
        string start = string.Create(CultureInfo.InvariantCulture, $"| {change} | ");
        string? row = File.ReadLines(Path.Combine(RepositoryLayout.Root, PlanPath))
            .SingleOrDefault(line => line.StartsWith(start, StringComparison.Ordinal));

        return row is null ? [] : InBackticks().Matches(row.Split(" | ")[1]).Select(match => match.Groups[1].Value);
    }

    /// <summary>The problem types that a source file writes without a constant of <see cref="ProblemCodes"/>.</summary>
    private static IEnumerable<string> ProblemTypesIn(string source) =>
        LiteralProblemType().Matches(source).Select(match => match.Groups[1].Value);

    /// <summary>The query and path parameters. A header has the usual form of HTTP, for example <c>Idempotency-Key</c>.</summary>
    private static IEnumerable<string> ParametersNotInSnakeCase(JsonObject contract) =>
        from operation in Members(contract, "operations")
        from parameter in Members(operation.Value, "parameters")
        let end = parameter.Key.LastIndexOf('@')
        let name = parameter.Key[..end]
        where parameter.Key[(end + 1)..] is "query" or "path" && !SnakeCase().IsMatch(name)
        select operation.Key + ": " + name;

    private static IEnumerable<string> MembersNotInSnakeCase(JsonObject contract) =>
        from schema in Members(contract, "schemas")
        from member in Members(schema.Value, "properties")
        where !SnakeCase().IsMatch(member.Key)
        select schema.Key + "." + member.Key;

    /// <summary>The <c>GET</c> operations that answer with an array, or with an object that has <c>items</c>.</summary>
    /// <param name="contract">The projection of an OpenAPI document.</param>
    /// <returns>The operation, whether it answers with a bare array, and whether a client can read all items page by page.</returns>
    private static IEnumerable<(string Operation, bool IsArray, bool IsPaged)> Lists(JsonObject contract)
    {
        foreach (KeyValuePair<string, JsonNode?> operation in Members(contract, "operations"))
        {
            JsonNode? answer = operation.Value?["responses"]?["200"]?["content"]?["application/json"];

            if (answer?["$ref"]?.GetValue<string>() is { } reference)
            {
                answer = contract["schemas"]?[reference[(reference.LastIndexOf('/') + 1)..]];
            }

            bool isArray = answer?["items"] is not null;
            JsonObject members = Members(answer, "properties");

            if (operation.Key.StartsWith("GET ", StringComparison.Ordinal) && (isArray || members.ContainsKey("items")))
            {
                JsonObject parameters = Members(operation.Value, "parameters");

                yield return (
                    operation.Key,
                    isArray,
                    parameters.ContainsKey("limit@query")
                        && parameters.ContainsKey("cursor@query")
                        && members.ContainsKey("next_cursor"));
            }
        }
    }

    private static JsonObject Contract(string document) => OpenApiContract.Project(OpenApiContract.Parse(document));

    private static JsonObject Members(JsonNode? node, string name) => node?[name] as JsonObject ?? [];

    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SnakeCase();

    [GeneratedRegex("`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InBackticks();

    [GeneratedRegex("""(?:ProblemCodes\.Base\s*[+,]\s*\$?"|ProblemCodes\.Base\}|kyberware\.net/problems/)([a-z0-9-]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralProblemType();
}
