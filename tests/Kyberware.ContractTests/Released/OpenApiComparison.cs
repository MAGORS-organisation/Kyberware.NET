namespace Kyberware.ContractTests.Released;

/// <summary>Compares two OpenAPI documents by the rules of section 2 of <c>docs/api-stability.md</c>.</summary>
/// <remarks>As in <see cref="SchemaComparison"/>, a part of the document without a rule is an error.</remarks>
public static class OpenApiComparison
{
    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    private static readonly string[] DocumentMembers = [.. SchemaComparison.Prose, "openapi", "info", "servers", "paths", "components"];

    private static readonly string[] PathMembers = [.. SchemaComparison.Prose, .. Methods];

    private static readonly string[] OperationMembers =
        [.. SchemaComparison.Prose, "operationId", "parameters", "requestBody", "responses", "security", "deprecated", "x-minimum-role", "x-instance-operator"];

    private static readonly string[] ParameterMembers = [.. SchemaComparison.Prose, "name", "in", "required", "deprecated", "schema"];

    private static readonly string[] HeaderMembers = [.. SchemaComparison.Prose, "required", "deprecated", "schema"];

    private static readonly string[] BodyMembers = [.. SchemaComparison.Prose, "required", "content"];

    private static readonly string[] AnswerMembers = [.. SchemaComparison.Prose, "headers", "content"];

    private static readonly string[] MediaMembers = ["schema"];

    private delegate void Adder(bool isBreaking, string what, string? name = null, string? where = null);

    /// <summary>Lists each difference.</summary>
    /// <param name="released">The document of the last release.</param>
    /// <param name="current">The present document.</param>
    /// <param name="roles">The roles, from the weakest to the strongest.</param>
    /// <returns>The differences, in the order of the documents.</returns>
    public static IReadOnlyList<ContractChange> Compare(JsonObject released, JsonObject current, IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(roles);

        List<ContractChange> changes = [];
        SchemaComparison schemas = new(released, current, changes);
        Dictionary<string, JsonObject> before = Operations(released);
        Dictionary<string, JsonObject> after = Operations(current);

        foreach ((string operation, JsonObject was) in before)
        {
            if (after.TryGetValue(operation, out JsonObject? now))
            {
                CompareOperation(operation, new Side(was, released), new Side(now, current), roles, schemas, changes);
            }
            else
            {
                changes.Add(new ContractChange(true, operation, "the route is removed, or it has a new name.", operation));
            }
        }

        changes.AddRange(after.Keys.Except(before.Keys, StringComparer.Ordinal)
            .Select(operation => new ContractChange(false, operation, "the route is new.", operation)));

        CompareCredentials(released, current, changes);

        return changes;
    }

    /// <summary>The operations of a document, for example <c>GET /api/v1/links</c>.</summary>
    internal static Dictionary<string, JsonObject> Operations(JsonObject document)
    {
        RefuseUnknown(document, DocumentMembers);
        Dictionary<string, JsonObject> operations = new(StringComparer.Ordinal);

        foreach ((string path, JsonNode? item) in document["paths"] as JsonObject ?? [])
        {
            RefuseUnknown(item!.AsObject(), PathMembers);

            foreach (string method in Methods)
            {
                if (item[method] is JsonObject operation)
                {
                    operations.Add(method.ToUpperInvariant() + " " + path, operation);
                }
            }
        }

        return operations;
    }

    private static void CompareCredentials(JsonObject released, JsonObject current, List<ContractChange> changes)
    {
        JsonObject before = released["components"]?["securitySchemes"] as JsonObject ?? [];
        JsonObject after = current["components"]?["securitySchemes"] as JsonObject ?? [];

        foreach ((string scheme, JsonNode? was) in before)
        {
            if (Facts(was) != Facts(after[scheme]))
            {
                changes.Add(new ContractChange(true, $"credential {scheme}", "it is sent in a different way.", scheme));
            }
        }

        changes.AddRange(after.Select(entry => entry.Key).Where(scheme => !before.ContainsKey(scheme))
            .Select(scheme => new ContractChange(false, $"credential {scheme}", "it is new.", scheme)));
    }

    private static void CompareOperation(
        string operation, Side was, Side now, IReadOnlyList<string> roles, SchemaComparison schemas, List<ContractChange> changes)
    {
        RefuseUnknown(was.Node, OperationMembers);
        RefuseUnknown(now.Node, OperationMembers);

        void Add(bool isBreaking, string what, string? name = null, string? where = null) =>
            changes.Add(new ContractChange(isBreaking, where ?? operation, what, name ?? operation));

        if (Text(was.Node, "operationId") != Text(now.Node, "operationId"))
        {
            Add(true, $"the operation is now `{Text(now.Node, "operationId")}`, before `{Text(was.Node, "operationId")}`; generated clients get another method.");
        }

        CompareDeprecation("the route", was.Node, now.Node, Add);
        CompareAccess(was.Node, now.Node, roles, Add);
        CompareParameters(operation, was, now, schemas, Add);
        CompareBody(operation, was, now, schemas, Add);
        CompareAnswers(operation, was, now, schemas, Add);
    }

    private static void CompareAccess(JsonObject was, JsonObject now, IReadOnlyList<string> roles, Adder add)
    {
        List<string[]> credentialsBefore = Credentials(was);
        List<string[]> credentialsAfter = Credentials(now);

        if (Text(credentialsBefore) != Text(credentialsAfter))
        {
            // Each credential that was sufficient must stay sufficient. A route without one has the empty list.
            add(
                !credentialsBefore.All(before => credentialsAfter.Any(after => after.All(before.Contains))),
                $"the credential is {Text(credentialsAfter)}, before {Text(credentialsBefore)}.");
        }

        string? roleBefore = Text(was, "x-minimum-role");
        string? roleAfter = Text(now, "x-minimum-role");

        if (roleBefore != roleAfter)
        {
            add(Rank(roles, roleAfter) > Rank(roles, roleBefore), $"the necessary role is `{roleAfter ?? "none"}`, before `{roleBefore ?? "none"}`.");
        }

        bool onlyOperator = IsTrue(now, "x-instance-operator");

        if (IsTrue(was, "x-instance-operator") != onlyOperator)
        {
            add(onlyOperator, onlyOperator ? "only the instance operator can use the route now." : "each tenant can use the route now.");
        }
    }

    private static void CompareParameters(string operation, Side was, Side now, SchemaComparison schemas, Adder add)
    {
        Dictionary<string, JsonObject> before = was.Parameters();
        Dictionary<string, JsonObject> after = now.Parameters();

        foreach ((string key, JsonObject parameter) in before)
        {
            string name = Text(parameter, "name")!;
            string where = $"{operation} {key}";

            if (!after.TryGetValue(key, out JsonObject? present))
            {
                add(true, "the parameter is removed, or it has a new name.", name, where);
                continue;
            }

            if (IsTrue(parameter, "required") != IsTrue(present, "required"))
            {
                add(IsTrue(present, "required"), IsTrue(present, "required") ? "the parameter is required now." : "the parameter is optional now.", name, where);
            }

            CompareDeprecation("the parameter", parameter, present, add, name, where);
            schemas.Compare(where, name, parameter["schema"], present["schema"], Flow.Request);
        }

        foreach ((string key, JsonObject parameter) in after.Where(entry => !before.ContainsKey(entry.Key)))
        {
            add(IsTrue(parameter, "required"), IsTrue(parameter, "required") ? "the parameter is new and required." : "the parameter is new.", Text(parameter, "name"), $"{operation} {key}");
        }
    }

    private static void CompareBody(string operation, Side was, Side now, SchemaComparison schemas, Adder add)
    {
        JsonObject? before = was.Body();
        JsonObject? after = now.Body();

        if (before is null && after is null)
        {
            return;
        }

        if (after is null)
        {
            add(true, "the route reads no body anymore.");
        }
        else if (before is null)
        {
            add(IsTrue(after, "required"), IsTrue(after, "required") ? "the route needs a body now." : "the route reads a body now.");
        }
        else
        {
            if (IsTrue(before, "required") != IsTrue(after, "required"))
            {
                add(IsTrue(after, "required"), IsTrue(after, "required") ? "the body is required now." : "the body is optional now.");
            }

            CompareContent(operation + " body", before, after, Flow.Request, schemas, add);
        }
    }

    private static void CompareAnswers(string operation, Side was, Side now, SchemaComparison schemas, Adder add)
    {
        Dictionary<string, JsonObject> before = was.Answers();
        Dictionary<string, JsonObject> after = now.Answers();

        foreach ((string status, JsonObject answer) in before)
        {
            string where = $"{operation} {status}";

            if (!after.TryGetValue(status, out JsonObject? present))
            {
                add(true, "the document does not have this answer anymore.", status, where);
                continue;
            }

            CompareContent(where, answer, present, Flow.Answer, schemas, add);
            CompareHeaders(where, was.Headers(answer), now.Headers(present), schemas, add);
        }

        foreach (string status in after.Keys.Except(before.Keys, StringComparer.Ordinal))
        {
            add(false, "the document has this answer now.", status, $"{operation} {status}");
        }
    }

    private static void CompareHeaders(
        string where, Dictionary<string, JsonObject> before, Dictionary<string, JsonObject> after, SchemaComparison schemas, Adder add)
    {
        foreach ((string header, JsonObject was) in before)
        {
            if (!after.TryGetValue(header, out JsonObject? now))
            {
                add(true, $"the header `{header}` is removed.", header, where);
                continue;
            }

            if (IsTrue(was, "required") != IsTrue(now, "required"))
            {
                add(IsTrue(was, "required"), IsTrue(was, "required") ? $"the header `{header}` can be absent now." : $"the header `{header}` is always there now.", header, where);
            }

            CompareDeprecation($"the header `{header}`", was, now, add, header, where);
            schemas.Compare($"{where} {header}", header, was["schema"], now["schema"], Flow.Answer);
        }

        foreach (string header in after.Keys.Except(before.Keys, StringComparer.Ordinal))
        {
            add(false, $"the header `{header}` is new.", header, where);
        }
    }

    private static void CompareContent(string where, JsonObject was, JsonObject now, Flow flow, SchemaComparison schemas, Adder add)
    {
        JsonObject before = was["content"] as JsonObject ?? [];
        JsonObject after = now["content"] as JsonObject ?? [];

        foreach ((string media, JsonNode? node) in before)
        {
            if (after[media] is { } present)
            {
                RefuseUnknown(node!.AsObject(), MediaMembers);
                RefuseUnknown(present.AsObject(), MediaMembers);
                schemas.Compare(where, media, node["schema"], present["schema"], flow);
            }
            else
            {
                add(true, $"`{media}` is removed.", media, where);
            }
        }

        foreach (string media in after.Select(entry => entry.Key).Where(media => before[media] is null))
        {
            add(false, $"`{media}` is new.", media, where);
        }
    }

    private static void CompareDeprecation(string what, JsonObject was, JsonObject now, Adder add, string? name = null, string? where = null)
    {
        if (IsTrue(was, "deprecated") != IsTrue(now, "deprecated"))
        {
            add(false, IsTrue(now, "deprecated") ? $"{what} is deprecated." : $"{what} is not deprecated anymore.", name, where);
        }
    }

    private static List<string[]> Credentials(JsonObject operation) =>
        operation["security"] is JsonArray { Count: > 0 } security
            ? [.. security.Select(option => option!.AsObject().SelectMany(scheme => scheme.Value!.AsArray().Select(scope => $"{scheme.Key}:{scope}").Prepend(scheme.Key)).ToArray())]
            : [[]];

    private static string Text(List<string[]> credentials) =>
        string.Join(" or ", credentials.Select(needed => needed.Length == 0 ? "none" : "`" + string.Join(" ", needed) + "`"));

    /// <summary>The place of a role in the list. No role, and one that is not in the list anymore, is before all others.</summary>
    private static int Rank(IReadOnlyList<string> roles, string? role)
    {
        for (int i = 0; i < roles.Count; i++)
        {
            if (roles[i] == role)
            {
                return i;
            }
        }

        return -1;
    }

    private static string? Text(JsonNode? node, string member) => node?[member]?.GetValue<string>();

    private static bool IsTrue(JsonNode? node, string member) => node?[member]?.GetValue<bool>() ?? false;

    private static string Facts(JsonNode? node) =>
        node is JsonObject members
            ? string.Join(",", members.Where(entry => !SchemaComparison.Prose.Contains(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Key + ":" + entry.Value?.ToJsonString()))
            : string.Empty;

    private static void RefuseUnknown(JsonObject node, string[] known)
    {
        if (node.Select(entry => entry.Key).FirstOrDefault(member => !known.Contains(member)) is { } unknown)
        {
            throw new NotSupportedException($"No rule says whether a change of `{unknown}` breaks a client. Add the rule to {nameof(OpenApiComparison)}.");
        }
    }

    /// <summary>An operation together with the document that its references point into.</summary>
    private sealed record Side(JsonObject Node, JsonObject Document)
    {
        internal Dictionary<string, JsonObject> Parameters() =>
            (Node["parameters"] as JsonArray ?? []).Select(parameter => Resolve(parameter, ParameterMembers))
                .ToDictionary(parameter => (Text(parameter, "in") == "query" ? "?" : Text(parameter, "in") + " ") + Text(parameter, "name"), StringComparer.Ordinal);

        internal JsonObject? Body() => Node["requestBody"] is { } body ? Resolve(body, BodyMembers) : null;

        internal Dictionary<string, JsonObject> Answers() =>
            (Node["responses"] as JsonObject ?? []).ToDictionary(answer => answer.Key, answer => Resolve(answer.Value, AnswerMembers), StringComparer.Ordinal);

        internal Dictionary<string, JsonObject> Headers(JsonObject answer) =>
            (answer["headers"] as JsonObject ?? []).ToDictionary(header => header.Key, header => Resolve(header.Value, HeaderMembers), StringComparer.Ordinal);

        private JsonObject Resolve(JsonNode? node, string[] known)
        {
            JsonObject resolved = node?["$ref"]?.GetValue<string>() is { } pointer
                ? pointer[2..].Split('/').Aggregate((JsonNode)Document, (at, name) => at[name]!).AsObject()
                : node!.AsObject();
            RefuseUnknown(resolved, known);

            return resolved;
        }
    }
}
