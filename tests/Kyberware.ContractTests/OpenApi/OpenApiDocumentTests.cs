using System.Text.RegularExpressions;

using Kyberware.ContractTests.Released;
using Kyberware.Control.Identity;

namespace Kyberware.ContractTests.OpenApi;

/// <summary>The OpenAPI document is complete: a client developer needs no other source.</summary>
[Collection(ControlApiTests.Name)]
public sealed partial class OpenApiDocumentTests(OpenApiDocumentFixture api)
{
    /// <summary>The routes that need no credential.</summary>
    private static readonly string[] Public = ["GET /.well-known/jwks.json", "GET /api/v1/auth/config", "POST /abuse-reports"];

    /// <summary>The members of a request that its answer leaves out on purpose.</summary>
    private static readonly string[] OnlyInTheRequest =
    [
        // A note about the change, for the list of the versions.
        "UpdateLinkRequest.change_note",
    ];

    private Dictionary<string, JsonObject> Operations => OpenApiComparison.Operations(api.Document);

    [Fact]
    public void TheDocument_IsOpenApi31() =>
        // The version decides how a schema says that a value can be null, and each generator of a client reads it.
        Assert.StartsWith("3.1", (string?)api.Document["openapi"], StringComparison.Ordinal);

    [Fact]
    public void EachOperation_HasATextForClients() =>
        AssertNone(
            from operation in Operations
            let text = $"{operation.Value["summary"]} {operation.Value["description"]}"
            where operation.Value["summary"] is null || text.Contains("Handles", StringComparison.Ordinal)
            select operation.Key,
            "Add .WithSummary() to the route. The comment of the handler is for the developers of Kyberware.");

    [Fact]
    public void EachParameter_HasAText() =>
        AssertNone(
            from operation in Operations
            from parameter in operation.Value["parameters"] as JsonArray ?? []
            let resolved = Resolved(parameter!)
            where string.IsNullOrWhiteSpace((string?)resolved["description"])
            select $"{operation.Key}: {resolved["name"]}",
            "Give the parameter of the handler a <param> comment, or [Description] in a record or in a lambda.");

    [Fact]
    public void EachMember_HasAText() =>
        AssertNone(
            from schema in api.Schemas
            from member in schema.Value!["properties"] as JsonObject ?? []
            where string.IsNullOrWhiteSpace(TextOf(member.Value!))
            select $"{schema.Key}.{member.Key}",
            "Give the member an XML comment. It is the text that a client developer reads.");

    [Fact]
    public void NoText_NamesATypeOfTheCode() =>
        // The generator writes the name of a type for <see cref="…"/>. A client developer does not have the type. It also
        // leaves the entities of XML as they are.
        AssertNone(
            from text in Texts(api.Document, string.Empty)
            from Match name in NameOfAType().Matches(text.Text)
            select $"{text.Path}: {name.Value}",
            "Write what the type means. A comment about the code belongs into <remarks>.");

    [Fact]
    public void EachOperation_NamesItsCredential()
    {
        AssertNone(Operations.Where(operation => operation.Value["security"] is null).Select(operation => operation.Key), "The operation has no `security`.");
        Assert.Equal(
            Public.Order(StringComparer.Ordinal),
            Operations.Where(operation => operation.Value["security"] is JsonArray { Count: 0 }).Select(operation => operation.Key).Order(StringComparer.Ordinal));
        AssertNone(
            from operation in Operations
            where operation.Key.Contains(" /api/v1/", StringComparison.Ordinal) && !Public.Contains(operation.Key)
            where !KyberwareRoles.All.Contains((string?)operation.Value["x-minimum-role"] ?? string.Empty)
            select operation.Key,
            "The operation has no `x-minimum-role`.");

        // An SDK key and an API key are different credentials for different routes.
        Assert.Equal(["ApiKey", "SdkKey"], api.Document["components"]!["securitySchemes"]!.AsObject().Select(scheme => scheme.Key).Order(StringComparer.Ordinal));
        AssertNone(
            from operation in Operations
            from credential in (operation.Value["security"] as JsonArray ?? []).SelectMany(option => option!.AsObject())
            where credential.Key != (operation.Key.Contains(" /v1/", StringComparison.Ordinal) ? "SdkKey" : "ApiKey")
            select $"{operation.Key}: {credential.Key}",
            "Only a route below /v1 takes an SDK key.");
    }

    [Fact]
    public void EachFailure_IsAProblemThatAllOperationsShare()
    {
        AssertNone(
            from operation in Operations
            from answer in operation.Value["responses"]!.AsObject()
            where int.Parse(answer.Key, CultureInfo.InvariantCulture) >= 400
            where ((string?)answer.Value!["$ref"])?.StartsWith("#/components/responses/", StringComparison.Ordinal) != true
            select $"{operation.Key} {answer.Key}",
            "Use .ProducesProblem().");
        AssertNone(
            from answer in api.Document["components"]!["responses"]!.AsObject()
            where answer.Value!["content"]?[ProblemContractTests.ProblemMediaType]?["schema"]?["$ref"]?.GetValue<string>() != "#/components/schemas/ProblemDetails"
            select answer.Key,
            "Each failure has the media type of RFC 9457.");
    }

    /// <summary>All routes share one text for 409, so only the text of a route can say which conflict it has.</summary>
    [Fact]
    public void EachRouteThatCanAnswerWriteConflict_NamesIt()
    {
        string[] routes =
        [
            "DELETE /api/v1/api-keys/{id}", "DELETE /api/v1/links/{id}", "DELETE /api/v1/tenants/{id}", "PATCH /api/v1/links/{id}",
            "PATCH /api/v1/tenants/{id}", "POST /api/v1/links/{id}/archive", "POST /api/v1/webhooks/deliveries/{id}/replay",
        ];

        Assert.Equal(
            routes,
            Operations
                .Where(operation => ((string?)operation.Value["description"])?.Contains("`write-conflict`", StringComparison.Ordinal) == true)
                .Select(operation => operation.Key)
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EachAnswerWithABody_SaysWhatIsInIt() =>
        AssertNone(
            from operation in Operations
            from answer in operation.Value["responses"]!.AsObject()
            where answer.Key is not ("204" or "304") && answer.Key[0] < '4'
            where answer.Value!["content"] is not JsonObject { Count: > 0 } content || content.Any(media => media.Value?["schema"] is null)
            select $"{operation.Key} {answer.Key}",
            "Use .Produces<T>() with the media type.");

    [Fact]
    public void EachAnswerOfTheManagementApi_HasItsVersion() =>
        AssertNone(
            from operation in Operations
            from answer in operation.Value["responses"]!.AsObject()
            where int.Parse(answer.Key, CultureInfo.InvariantCulture) < 400
            let has = answer.Value!["headers"]?[ManagementApiVersion.Header] is not null
            where has != operation.Key.Contains(" /api/v1/", StringComparison.Ordinal)
            select $"{operation.Key} {answer.Key}",
            $"Each answer of /api/v1/* has the header {ManagementApiVersion.Header}, and no other answer has it.");

    [Fact]
    public void NoAnswer_ClosesWhatALaterReleaseCanExtend()
    {
        HashSet<string> answers = SchemasOf(operation => operation["responses"]);

        AssertNone(
            from schema in api.Schemas
            where answers.Contains(schema.Key)
            from part in Parts(schema.Value!).Prepend((Path: string.Empty, Node: schema.Value!.AsObject()))
            where part.Node["enum"] is not null || part.Node["additionalProperties"] is JsonValue
            select $"{schema.Key}{part.Path}",
            "A client must accept a new value and a new member of an answer: docs/api-stability.md, section 2.");
    }

    [Fact]
    public void AMemberOfAnAnswer_IsAbsentAndNotNull()
    {
        HashSet<string> requests = SchemasOf(operation => new JsonArray(operation["requestBody"]?.DeepClone(), operation["parameters"]?.DeepClone()));

        AssertNone(
            from schema in SchemasOf(operation => operation["responses"]).Except(requests, StringComparer.Ordinal)
            from member in api.Schemas[schema]!["properties"] as JsonObject ?? []
            where member.Value!["oneOf"] is not null || (member.Value["type"] as JsonArray)?.Any(type => (string?)type == "null") == true
            select $"{schema}.{member.Key}",
            "An answer omits a member that has no value: docs/api-stability.md, section 3.");
    }

    [Fact]
    public void EachMemberThatARequestCanSet_IsInTheAnswer() =>
        AssertNone(
            from operation in Operations
            where operation.Key.StartsWith("POST ", StringComparison.Ordinal) || operation.Key.StartsWith("PATCH ", StringComparison.Ordinal)
            let request = SchemaOf(operation.Value["requestBody"])
            let answer = SchemaOf(operation.Value["responses"]!["201"] ?? operation.Value["responses"]!["200"])
            where answer.Contains(Resource(request), StringComparison.Ordinal)
            from member in api.Schemas[request]!["properties"]!.AsObject()
            where api.Schemas[answer]!["properties"]![member.Key] is null
            let name = $"{request}.{member.Key}"
            where !OnlyInTheRequest.Contains(name)
            select $"{operation.Key}: {name} is not in {answer}",
            "Add the member to the answer. A client cannot read what is stored, and a tool that compares the state with its own cannot work.");

    [Fact]
    public void TheValuesInAText_AreTheValuesOfTheSchema()
    {
        IEnumerable<(string Place, string? Text, JsonNode Schema)> members =
            from schema in api.Schemas
            from member in schema.Value!["properties"] as JsonObject ?? []
            select ($"{schema.Key}.{member.Key}", TextOf(member.Value!), Resolved(member.Value!));
        IEnumerable<(string Place, string? Text, JsonNode Schema)> parameters =
            from operation in Operations
            from parameter in operation.Value["parameters"] as JsonArray ?? []
            where parameter!["$ref"] is null
            select ($"{operation.Key} ?{parameter["name"]}", (string?)parameter["description"], parameter["schema"]!);

        AssertNone(
            from place in members.Concat(parameters)
            let named = NamedValues(place.Text ?? string.Empty)
            where named.Count > 0
            let holder = place.Schema["items"] ?? place.Schema
            let listed = ((holder["enum"] ?? holder["examples"]) as JsonArray)?.Select(value => (string?)value).OfType<string>().ToHashSet(StringComparer.Ordinal)
            where listed is null || !listed.SetEquals(named)
            select $"{place.Place}: the text has {string.Join(", ", named.Order(StringComparer.Ordinal))}; the schema has {string.Join(", ", listed?.Order(StringComparer.Ordinal).ToArray() ?? ["no list"])}",
            "Add the place to KnownValues, or correct the text.");
    }

    /// <summary>The resource that a request is about: <c>App</c> for <c>CreateAppRequest</c>.</summary>
    private static string Resource(string request) => ResourceInAName().Match(request) is { Success: true } match ? match.Groups[1].Value : "\0";

    /// <summary>The name of the first schema in a request or in an answer, or an empty text.</summary>
    private static string SchemaOf(JsonNode? message) =>
        ((string?)(message?["content"] as JsonObject)?.FirstOrDefault().Value?["schema"]?["$ref"] ?? string.Empty).Split('/')[^1];

    /// <summary>The text of a member. A member that can be null and is an object has it one level deeper.</summary>
    private static string? TextOf(JsonNode member) =>
        (string?)member["description"] ?? (member["oneOf"] as JsonArray)?.Select(option => (string?)option!["description"]).FirstOrDefault(text => text is not null);

    /// <summary>The values that a text gives as a complete list: <c>`a`, `b` or `c`</c>.</summary>
    private static HashSet<string> NamedValues(string text) =>
        text.Contains("for example", StringComparison.OrdinalIgnoreCase)
            ? []
            : [.. ListOfValues().Match(text).Value.Split('`').Where((_, index) => index % 2 == 1)];

    private JsonNode Resolved(JsonNode node) =>
        (string?)node["$ref"] is { } pointer
            ? pointer[2..].Split('/').Aggregate((JsonNode)api.Document, (at, name) => at[name]!)
            : node;

    private HashSet<string> SchemasOf(Func<JsonObject, JsonNode?> part)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        Stack<JsonNode> open = new(Operations.Values.Select(part).OfType<JsonNode>());

        while (open.TryPop(out JsonNode? node))
        {
            foreach (string pointer in References(node).Where(names.Add))
            {
                open.Push(pointer[2..].Split('/').Aggregate((JsonNode)api.Document, (at, name) => at[name]!));
            }
        }

        return [.. names.Where(name => name.Contains("/schemas/", StringComparison.Ordinal)).Select(name => name.Split('/')[^1])];
    }

    private static IEnumerable<string> References(JsonNode node) =>
        Reference().Matches(node.ToJsonString()).Select(match => match.Groups[1].Value);

    private static IEnumerable<(string Path, JsonObject Node)> Parts(JsonNode schema) =>
        (schema["properties"] as JsonObject ?? []).SelectMany(member => Nested("." + member.Key, member.Value!));

    private static IEnumerable<(string Path, JsonObject Node)> Nested(string path, JsonNode schema) =>
        schema is JsonObject own
            ? [(path, own), .. own["items"] is { } items ? Nested(path + "[]", items) : [], .. Parts(own).Select(part => (path + part.Path, part.Node))]
            : [];

    /// <summary>Each summary and description of a document, with its place.</summary>
    private static IEnumerable<(string Path, string Text)> Texts(JsonNode? node, string path) => node switch
    {
        JsonObject members => members.SelectMany(member =>
            member.Key is "summary" or "description" && member.Value is JsonValue text
                ? [($"{path}/{member.Key}", text.GetValue<string>())]
                : Texts(member.Value, $"{path}/{member.Key}")),
        JsonArray items => items.SelectMany((item, index) => Texts(item, $"{path}/{index.ToString(CultureInfo.InvariantCulture)}")),
        _ => [],
    };

    private static void AssertNone(IEnumerable<string> found, string correction)
    {
        string[] lines = [.. found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        Assert.True(lines.Length == 0, $"{correction}{Environment.NewLine}{string.Join(Environment.NewLine, lines.Select(line => "  " + line))}");
    }

    [GeneratedRegex("`[a-z0-9_:.]+`(?:, `[a-z0-9_:.]+`)*,? (?:or|and) `[a-z0-9_:.]+`", RegexOptions.CultureInvariant)]
    private static partial Regex ListOfValues();

    [GeneratedRegex("\"\\$ref\":\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex("^(?:Create|Update)(?:Own)?([A-Z][A-Za-z]+)Request$", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceInAName();

    /// <summary>Two words that are written together, for example <c>PlatformNames</c>. The other names of this form are known to a client developer.</summary>
    [GeneratedRegex(@"(?<![\w/:.`-])(?!KyberwareSdk|KyberwareSDK|OpenID|ClickHouse|PostgreSQL|TikTok|LinkedIn)[A-Z][a-z]+[A-Z]\w+(?![\w:/-])|&[a-z]+;", RegexOptions.CultureInvariant)]
    private static partial Regex NameOfAType();
}
