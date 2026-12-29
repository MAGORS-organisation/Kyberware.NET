namespace Kyberware.ContractTests.Released;

/// <summary>Who writes a value, and who has to read it.</summary>
public enum Flow
{
    /// <summary>A client writes the value, for example a member of a request.</summary>
    Request = 0,

    /// <summary>Kyberware writes the value, for example a member of an answer or of a webhook payload.</summary>
    Answer = 1,

    /// <summary>The operator writes the value. A different default is no break, but the operator must hear of it.</summary>
    Setting = 2,
}

/// <summary>One difference between the released contract and the present one.</summary>
/// <param name="IsBreaking">Whether <c>docs/api-stability.md</c> permits it only in a new major version.</param>
/// <param name="Where">The place, for example <c>GET /api/v1/links ?limit</c>.</param>
/// <param name="What">The change, in words.</param>
/// <param name="Name">The public name that <c>CHANGELOG.md</c> has to mention.</param>
public sealed record ContractChange(bool IsBreaking, string Where, string What, string Name)
{
    /// <inheritdoc />
    public override string ToString() => $"{Where}: {What}";
}

/// <summary>Compares two schemas by the rules of section 2 of <c>docs/api-stability.md</c>.</summary>
/// <remarks>
/// A request may accept more than before, and an answer may promise more than before. The opposite breaks a client. A
/// keyword without a rule is an error, so a part of the contract cannot stay unwatched.
/// </remarks>
/// <param name="released">The document that holds the released schemas.</param>
/// <param name="current">The document that holds the present ones.</param>
/// <param name="changes">Receives each difference.</param>
public sealed class SchemaComparison(JsonObject released, JsonObject current, ICollection<ContractChange> changes)
{
    /// <summary>Text for people, which no client reads.</summary>
    internal static readonly HashSet<string> Prose =
        new(["description", "summary", "title", "$comment", "$id", "$schema", "externalDocs", "tags"], StringComparer.Ordinal);

    private static readonly string[] LowerBounds = ["minimum", "exclusiveMinimum", "minLength", "minItems", "minProperties", "minContains"];

    private static readonly string[] UpperBounds = ["maximum", "exclusiveMaximum", "maxLength", "maxItems", "maxProperties", "maxContains"];

    /// <summary>Keywords whose value cannot be compared as wider or narrower. A new one restricts, a missing one permits.</summary>
    private static readonly string[] Restrictions =
        ["format", "pattern", "multipleOf", "uniqueItems", "not", "contains", "anyOf", "oneOf", "if", "then", "else"];

    private static readonly HashSet<string> Known = new(
        [
            .. Prose, .. LowerBounds, .. UpperBounds, .. Restrictions,
            "type", "enum", "const", "examples", "default", "deprecated", "required", "properties", "propertyNames", "items", "additionalProperties",

            // Schemas that are compared where a reference uses them.
            "definitions", "$defs",
        ],
        StringComparer.Ordinal);

    private readonly HashSet<string> _compared = new(StringComparer.Ordinal);

    /// <summary>Compares two schemas and everything below them.</summary>
    /// <param name="where">The place of the schema.</param>
    /// <param name="name">Its public name.</param>
    /// <param name="was">The released schema.</param>
    /// <param name="now">The present schema.</param>
    /// <param name="flow">Who writes the value.</param>
    public void Compare(string where, string name, JsonNode? was, JsonNode? now, Flow flow)
    {
        Place before = Place.Of(was, released);
        Place after = Place.Of(now, current);

        if (before.Reference is { } reference && reference == after.Reference)
        {
            // What stands next to a reference, for example `null` or `deprecated`, is a fact of this place.
            CompareShapes(where, name, before.Beside, after.Beside, flow);

            // The schema itself is compared once for each direction, whatever the number of places that use it.
            if (_compared.Add($"{flow} {reference}"))
            {
                CompareShapes($"{reference} ({flow.ToString().ToLowerInvariant()})", name, before.Schema, after.Schema, flow);
            }

            return;
        }

        if (before.Reference != after.Reference)
        {
            Break(where, name, $"the schema is `{after.Reference ?? "inline"}`, before `{before.Reference ?? "inline"}`; generated clients get another type.");

            if (!_compared.Add($"{flow} {before.Reference} {after.Reference}"))
            {
                return;
            }
        }

        CompareShapes(where, name, before.Whole, after.Whole, flow);
    }

    /// <summary>The keywords of a schema with its references and its <c>allOf</c> resolved.</summary>
    /// <param name="schema">The schema.</param>
    /// <param name="document">The document that its references point into.</param>
    /// <returns>The keywords; none for a schema that does not exist.</returns>
    internal static JsonObject Flatten(JsonNode? schema, JsonObject document) => Place.Of(schema, document).Whole.Keywords;

    /// <summary>A schema with each reference in it resolved, and without prose.</summary>
    /// <param name="node">The schema, or a part of it.</param>
    /// <param name="document">The document that its references point into.</param>
    /// <returns>A copy that needs no document.</returns>
    internal static JsonNode Expand(JsonNode node, JsonObject document) => Expand(node, document, isMap: false);

    /// <param name="node">The schema, or a part of it.</param>
    /// <param name="document">The document that its references point into.</param>
    /// <param name="isMap">Whether the keys are the names of members. Such a name can be the same as a keyword for prose.</param>
    private static JsonNode Expand(JsonNode node, JsonObject document, bool isMap) => node switch
    {
        JsonObject schema when !isMap && schema["$ref"]?.GetValue<string>() is { } pointer =>
            Expand(Merge(Without(schema, "$ref"), Resolve(pointer, document)), document),
        JsonObject members => new JsonObject(members
            .Where(entry => entry.Value is not null && (isMap || !Prose.Contains(entry.Key)))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => KeyValuePair.Create(entry.Key, (JsonNode?)Expand(entry.Value!, document, !isMap && entry.Key == "properties")))),
        JsonArray items => new JsonArray([.. items.Select(item => item is null ? null : Expand(item, document, isMap: false))]),
        _ => node.DeepClone(),
    };

    private void CompareShapes(string where, string name, Shape before, Shape after, Flow flow)
    {
        CompareTypes(where, name, before, after, flow);
        CompareValues(where, name, before, after, flow);
        CompareBounds(where, name, before, after, flow);
        CompareRestrictions(where, name, before, after, flow);
        CompareDefault(where, name, before, after, flow);
        CompareMembers(where, before, after, flow);
        CompareOtherMembers(where, name, before, after, flow);

        if (before.Names is not null || after.Names is not null)
        {
            Compare(where + "{name}", name, before.Names, after.Names, flow);
        }

        if (before.Items is not null || after.Items is not null)
        {
            Compare(where + "[]", name, before.Items, after.Items, flow);
        }

        if (before.IsDeprecated != after.IsDeprecated)
        {
            Extend(where, name, after.IsDeprecated ? "it is deprecated." : "it is not deprecated anymore.");
        }
    }

    private void CompareTypes(string where, string name, Shape before, Shape after, Flow flow)
    {
        // No type means each type.
        bool narrower = after.Types.Count > 0 && (before.Types.Count == 0 || before.Types.Except(after.Types, StringComparer.Ordinal).Any());
        bool wider = before.Types.Count > 0 && (after.Types.Count == 0 || after.Types.Except(before.Types, StringComparer.Ordinal).Any());

        if (narrower || wider)
        {
            // Another type is both: the reader does not expect the new one, and the writer cannot send the old one.
            Report(flow == Flow.Answer ? wider : narrower, where, name, $"the type is `{after.TypeText}`, before `{before.TypeText}`.");
        }
    }

    private void CompareValues(string where, string name, Shape before, Shape after, Flow flow)
    {
        if (before.Values is not null && after.Values is not null)
        {
            foreach (string value in before.Values.Except(after.Values, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                Break(where, value.Trim('"'), $"the value {value} is removed.");
            }

            foreach (string value in after.Values.Except(before.Values, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                Extend(where, value.Trim('"'), $"the value {value} is new.");
            }
        }
        else if (before.Values is not null)
        {
            Break(where, name, "the document does not list the values anymore.");
        }
        else if (after is { Values: not null, IsClosed: false })
        {
            Extend(where, name, "the document lists the values now.");
        }

        if (!before.IsClosed && after.IsClosed)
        {
            Report(flow != Flow.Answer, where, name, "only the listed values are permitted now.");
        }
        else if (before.IsClosed && !after.IsClosed)
        {
            Extend(where, name, "other values than the listed ones are possible now.");
        }
    }

    private void CompareBounds(string where, string name, Shape before, Shape after, Flow flow)
    {
        foreach (string keyword in LowerBounds.Concat(UpperBounds))
        {
            decimal? was = before.Number(keyword);
            decimal? now = after.Number(keyword);

            if (was == now)
            {
                continue;
            }

            bool tighter = now is not null && (was is null || (LowerBounds.Contains(keyword) ? now > was : now < was));

            Report(
                tighter == (flow != Flow.Answer),
                where,
                name,
                $"`{keyword}` is {now?.ToString(CultureInfo.InvariantCulture) ?? "gone"}, before {was?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        }
    }

    private void CompareRestrictions(string where, string name, Shape before, Shape after, Flow flow)
    {
        foreach (string keyword in Restrictions)
        {
            string? was = before.Expanded(keyword);
            string? now = after.Expanded(keyword);

            if (was == now)
            {
                continue;
            }

            bool isBreaking = (was, now, flow) switch
            {
                (null, _, Flow.Answer) => false,
                (null, _, _) => true,
                (_, null, Flow.Answer) => true,
                (_, null, _) => false,
                _ => true,
            };

            Report(isBreaking, where, name, $"`{keyword}` is {now ?? "gone"}, before {was ?? "none"}.");
        }
    }

    private void CompareDefault(string where, string name, Shape before, Shape after, Flow flow)
    {
        string? was = before.Text("default");
        string? now = after.Text("default");

        if (was != now)
        {
            Report(was is not null && flow != Flow.Setting, where, name, $"the default is {now ?? "gone"}, before {was ?? "not documented"}.");
        }
    }

    private void CompareMembers(string where, Shape before, Shape after, Flow flow)
    {
        foreach ((string member, JsonNode? schema) in before.Members)
        {
            if (after.Members.TryGetValue(member, out JsonNode? present))
            {
                Compare($"{where}.{member}", member, schema, present, flow);
            }
            else
            {
                Break($"{where}.{member}", member, "it is removed, or it has a new name.");
            }
        }

        foreach (string member in after.Members.Keys.Except(before.Members.Keys, StringComparer.Ordinal))
        {
            bool isNeeded = flow != Flow.Answer && after.Required.Contains(member);
            Report(isNeeded, $"{where}.{member}", member, isNeeded ? "it is new and required." : "it is new.");
        }

        // A schema can require a member that it does not describe. A new and a removed member are already in the list.
        foreach (string member in after.Required.Except(before.Required, StringComparer.Ordinal).Where(member => before.Members.ContainsKey(member) || !after.Members.ContainsKey(member)))
        {
            Report(flow != Flow.Answer, $"{where}.{member}", member, flow == Flow.Answer ? "it is always there now." : "it is required now.");
        }

        foreach (string member in before.Required.Except(after.Required, StringComparer.Ordinal).Where(member => after.Members.ContainsKey(member) || !before.Members.ContainsKey(member)))
        {
            Report(flow == Flow.Answer, $"{where}.{member}", member, flow == Flow.Answer ? "it can be absent now." : "it is optional now.");
        }
    }

    private void CompareOtherMembers(string where, string name, Shape before, Shape after, Flow flow)
    {
        if (before.IsOpen != after.IsOpen)
        {
            // A client must accept a new member of an answer in any case.
            Report(!after.IsOpen && flow != Flow.Answer, where, name, after.IsOpen ? "members with other names are permitted now." : "members with other names are refused now.");
        }
        else if (before.Other is not null || after.Other is not null)
        {
            Compare(where + "{}", name, before.Other, after.Other, flow);
        }
    }

    private void Report(bool isBreaking, string where, string name, string what) =>
        changes.Add(new ContractChange(isBreaking, where, what, name));

    private void Break(string where, string name, string what) => Report(true, where, name, what);

    private void Extend(string where, string name, string what) => Report(false, where, name, what);

    private static JsonObject Resolve(string pointer, JsonObject document) =>
        pointer[2..].Split('/').Aggregate((JsonNode)document, (node, name) => node[name] ?? throw new InvalidOperationException($"{pointer} does not exist."))
            .AsObject();

    private static JsonObject Without(JsonObject schema, string keyword) =>
        new(schema.Where(entry => entry.Key != keyword).Select(entry => KeyValuePair.Create(entry.Key, entry.Value?.DeepClone())));

    /// <summary>One schema that says the same as two that are both in force.</summary>
    private static JsonObject Merge(JsonObject one, JsonObject other)
    {
        JsonObject merged = one.DeepClone().AsObject();

        foreach ((string keyword, JsonNode? value) in other)
        {
            merged[keyword] = (merged[keyword], value) switch
            {
                (null, _) => value?.DeepClone(),
                (JsonObject known, JsonObject more) when keyword is "properties" => Merge(known, more),
                (JsonArray known, JsonArray more) when keyword is "required" =>
                    new JsonArray([.. known.Concat(more).Select(member => member!.GetValue<string>()).Distinct(StringComparer.Ordinal).Select(member => (JsonNode)member)]),
                ({ } known, _) when Prose.Contains(keyword) || JsonNode.DeepEquals(known, value) => known.DeepClone(),
                _ => throw new NotSupportedException($"Two parts of one schema have a different `{keyword}`. Add a rule to {nameof(SchemaComparison)}."),
            };
        }

        return merged;
    }

    /// <summary>A schema where it is used.</summary>
    /// <param name="Reference">The name of the schema, or <see langword="null"/> for one that is written here.</param>
    /// <param name="Beside">What stands next to the reference: <c>null</c>, and keywords such as <c>deprecated</c>.</param>
    /// <param name="Schema">The schema itself.</param>
    /// <param name="Whole">Both together.</param>
    private sealed record Place(string? Reference, Shape Beside, Shape Schema, Shape Whole)
    {
        internal static Place Of(JsonNode? schema, JsonObject document)
        {
            string? reference = null;
            bool isNullable = false;
            JsonObject beside = [];
            JsonObject keywords = schema switch
            {
                JsonObject own => own,

                // `false` permits nothing.
                JsonValue flag when !flag.GetValue<bool>() => new JsonObject { ["not"] = new JsonObject() },
                _ => [],
            };

            while (true)
            {
                if (keywords["$ref"]?.GetValue<string>() is { } pointer)
                {
                    JsonObject siblings = Without(keywords, "$ref");
                    keywords = Resolve(pointer, document);

                    if (reference is null)
                    {
                        reference = pointer[(pointer.LastIndexOf('/') + 1)..];
                        beside = siblings;
                    }
                    else
                    {
                        keywords = Merge(siblings, keywords);
                    }
                }
                else if ((Nullable(keywords, "oneOf") ?? Nullable(keywords, "anyOf")) is { } other)
                {
                    isNullable = true;
                    keywords = other;
                }
                else if (keywords["allOf"] is JsonArray parts)
                {
                    keywords = parts.Aggregate(Without(keywords, "allOf"), (merged, part) => Merge(merged, Of(part, document).Whole.Keywords));
                }
                else
                {
                    return new Place(
                        reference,
                        new Shape(beside, document, isNullable, reference),
                        new Shape(keywords, document, isNullable && reference is null),
                        new Shape(Merge(beside, keywords), document, isNullable));
                }
            }
        }

        /// <summary>The schema that stands together with <c>null</c> in a list of two, with the keywords around the list.</summary>
        private static JsonObject? Nullable(JsonObject keywords, string list) =>
            keywords[list] is JsonArray { Count: 2 } branches && branches.Count(IsNull) == 1
                ? Merge(Without(keywords, list), branches.Single(branch => !IsNull(branch))!.AsObject())
                : null;

        private static bool IsNull(JsonNode? schema) => schema?["type"] is JsonValue type && type.GetValue<string>() == "null";
    }

    /// <summary>The parts of a schema that a client can notice.</summary>
    private sealed class Shape
    {
        private readonly JsonObject _document;

        /// <param name="keywords">The keywords, without a reference and without <c>allOf</c>.</param>
        /// <param name="document">The document that the references below point into.</param>
        /// <param name="isNullable">Whether <c>null</c> is permitted too.</param>
        /// <param name="reference">For the keywords next to a reference, its name, which then is the type.</param>
        internal Shape(JsonObject keywords, JsonObject document, bool isNullable, string? reference = null)
        {
            foreach (string keyword in keywords.Select(entry => entry.Key))
            {
                if (!Known.Contains(keyword))
                {
                    throw new NotSupportedException($"No rule says whether a change of `{keyword}` breaks a client. Add the rule to {nameof(SchemaComparison)}.");
                }
            }

            _document = document;
            Keywords = keywords;
            Types = keywords["type"] switch
            {
                null when reference is not null => [reference],
                null => [],
                JsonArray several => [.. several.Select(type => type!.GetValue<string>())],
                JsonNode one => [one.GetValue<string>()],
            };

            if (isNullable && Types.Count > 0)
            {
                Types.Add("null");
            }

            JsonArray? closed = keywords["enum"] as JsonArray ?? (keywords["const"] is { } constant ? [constant.DeepClone()] : null);
            IsClosed = closed is not null;
            Values = (closed ?? keywords["examples"] as JsonArray)?.Select(value => value?.ToJsonString() ?? "null").ToHashSet(StringComparer.Ordinal);
            Required = (keywords["required"] as JsonArray)?.Select(member => member!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
            Members = (keywords["properties"] as JsonObject)?.ToDictionary(StringComparer.Ordinal) ?? [];
            Names = keywords["propertyNames"];
            Items = keywords["items"];
            Other = keywords["additionalProperties"] as JsonObject;
            IsOpen = keywords["additionalProperties"] is not JsonValue flag || flag.GetValue<bool>();
            IsDeprecated = keywords["deprecated"]?.GetValue<bool>() ?? false;
        }

        internal JsonObject Keywords { get; }

        internal HashSet<string> Types { get; }

        internal string TypeText => Types.Count == 0 ? "any" : string.Join(" or ", Types.Order(StringComparer.Ordinal));

        internal HashSet<string>? Values { get; }

        internal bool IsClosed { get; }

        internal HashSet<string> Required { get; }

        internal Dictionary<string, JsonNode?> Members { get; }

        /// <summary>What each name must agree with that a writer chooses.</summary>
        internal JsonNode? Names { get; }

        internal JsonNode? Items { get; }

        internal JsonObject? Other { get; }

        internal bool IsOpen { get; }

        internal bool IsDeprecated { get; }

        internal decimal? Number(string keyword) =>
            Keywords[keyword] is { } value ? decimal.Parse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture) : null;

        internal string? Text(string keyword) => Keywords[keyword]?.ToJsonString();

        /// <summary>The value of a keyword with each reference in it resolved, and without prose.</summary>
        internal string? Expanded(string keyword) => Keywords[keyword] is { } value ? Expand(value, _document).ToJsonString() : null;
    }
}
