namespace Kyberware.ContractTests.Released;

/// <summary>The comparison of two schemas follows the rules of section 2 of <c>docs/api-stability.md</c>.</summary>
public sealed class SchemaComparisonTests
{
    // The three columns: a request, an answer, a setting. B breaks, c is compatible, - is no change.
    [Theory]
    [InlineData("""{"type":"string"}""", """{"type":["string","null"]}""", "cBc")]
    [InlineData("""{"type":["string","null"]}""", """{"type":"string"}""", "BcB")]
    [InlineData("""{"type":"integer"}""", """{"type":"string"}""", "BBB")]
    [InlineData("""{"type":"integer"}""", """{}""", "cBc")]
    [InlineData("""{}""", """{"type":"integer"}""", "BcB")]
    [InlineData("""{"type":"string","enum":["a","b"]}""", """{"type":"string","enum":["a"]}""", "BBB")]
    [InlineData("""{"type":"string","enum":["a"]}""", """{"type":"string","enum":["a","b"]}""", "ccc")]
    [InlineData("""{"type":"string","examples":["a"]}""", """{"type":"string","enum":["a"]}""", "BcB")]
    [InlineData("""{"type":"string","enum":["a"]}""", """{"type":"string","examples":["a"]}""", "ccc")]
    [InlineData("""{"type":"string","examples":["a"]}""", """{"type":"string"}""", "BBB")]
    [InlineData("""{"type":"string","enum":["a"]}""", """{"type":"string"}""", "BBB")]
    [InlineData("""{"type":"string"}""", """{"type":"string","examples":["a"]}""", "ccc")]
    [InlineData("""{"type":"string"}""", """{"type":"string","enum":["a"]}""", "BcB")]
    [InlineData("""{"const":"a"}""", """{"const":"b"}""", "BBB")]
    [InlineData("""{"type":"integer","maximum":10}""", """{"type":"integer","maximum":5}""", "BcB")]
    [InlineData("""{"type":"integer","maximum":10}""", """{"type":"integer","maximum":20}""", "cBc")]
    [InlineData("""{"type":"integer","minimum":1}""", """{"type":"integer","minimum":2}""", "BcB")]
    [InlineData("""{"type":"integer","minimum":1}""", """{"type":"integer"}""", "cBc")]
    [InlineData("""{"type":"integer"}""", """{"type":"integer","minimum":1}""", "BcB")]
    [InlineData("""{"type":"string"}""", """{"type":"string","pattern":"^a$"}""", "BcB")]
    [InlineData("""{"type":"string","pattern":"^a$"}""", """{"type":"string","pattern":"^b$"}""", "BBB")]
    [InlineData("""{"type":"string","format":"uuid"}""", """{"type":"string"}""", "cBc")]
    [InlineData("""{"type":"integer","default":50}""", """{"type":"integer","default":20}""", "BBc")]
    [InlineData("""{"type":"integer","default":50}""", """{"type":"integer"}""", "BBc")]
    [InlineData("""{"type":"integer"}""", """{"type":"integer","default":20}""", "ccc")]
    [InlineData("""{"properties":{"a":{}}}""", """{"properties":{}}""", "BBB")]
    [InlineData("""{"properties":{}}""", """{"properties":{"a":{}}}""", "ccc")]
    [InlineData("""{"properties":{}}""", """{"properties":{"a":{}},"required":["a"]}""", "BcB")]
    [InlineData("""{"properties":{"a":{}}}""", """{"properties":{"a":{}},"required":["a"]}""", "BcB")]
    [InlineData("""{"properties":{"a":{}},"required":["a"]}""", """{"properties":{"a":{}}}""", "cBc")]
    [InlineData("""{"type":"object"}""", """{"type":"object","required":["a"]}""", "BcB")]
    [InlineData("""{"type":"object"}""", """{"type":"object","additionalProperties":false}""", "BcB")]
    [InlineData("""{"type":"object","additionalProperties":false}""", """{"type":"object"}""", "ccc")]
    [InlineData("""{"type":"object","additionalProperties":{"type":"string"}}""", """{"type":"object","additionalProperties":{"type":"integer"}}""", "BBB")]
    [InlineData("""{"type":"object"}""", """{"type":"object","additionalProperties":{"type":"string"}}""", "BcB")]
    [InlineData("""{"type":"object"}""", """{"type":"object","propertyNames":{"maxLength":5}}""", "BcB")]
    [InlineData("""{"type":"object","propertyNames":{"maxLength":5}}""", """{"type":"object","propertyNames":{"maxLength":10}}""", "cBc")]
    [InlineData("""{"type":"object","maxProperties":5}""", """{"type":"object","maxProperties":10}""", "cBc")]
    [InlineData("""{"type":"array","items":{"type":"string"}}""", """{"type":"array","items":{"type":"integer"}}""", "BBB")]
    [InlineData("""{"type":"array"}""", """{"type":"array","items":false}""", "BcB")]
    [InlineData("""{"type":"string"}""", """{"type":"string","deprecated":true}""", "ccc")]
    [InlineData("""{"type":"string","description":"One."}""", """{"type":"string","description":"Two."}""", "---")]
    public void AChange_IsJudgedByWhoWritesTheValue(string was, string now, string expected) => Assert.Equal(expected, Verdicts(was, now));

    // A schema with a name, S, stands at two places. The facts next to a reference belong to one place.
    [Theory]
    [InlineData("""{"$ref":"#/$defs/S"}""", """{"oneOf":[{"type":"null"},{"$ref":"#/$defs/S"}]}""", "cBc")]
    [InlineData("""{"oneOf":[{"type":"null"},{"$ref":"#/$defs/S"}]}""", """{"$ref":"#/$defs/S"}""", "BcB")]
    [InlineData("""{"$ref":"#/$defs/S"}""", """{"$ref":"#/$defs/S","deprecated":true}""", "ccc")]
    [InlineData("""{"$ref":"#/$defs/S"}""", """{"$ref":"#/$defs/T"}""", "BBB")]
    [InlineData("""{"$ref":"#/$defs/S"}""", """{"type":"object","properties":{"a":{"type":"string"}}}""", "BBB")]
    [InlineData("""{"allOf":[{"$ref":"#/$defs/S"}],"properties":{"b":{}}}""", """{"allOf":[{"$ref":"#/$defs/S"}]}""", "BBB")]
    [InlineData("""{"$ref":"#/$defs/S"}""", """{"$ref":"#/$defs/S","description":"Other."}""", "---")]
    public void AFactNextToAReference_IsSeenAtEachPlace(string was, string now, string expected)
    {
        const string Definitions = """{"S":{"type":"object","properties":{"a":{"type":"string"}}},"T":{"type":"object","properties":{"a":{"type":"string"}}}}""";

        Assert.Equal(expected, Verdicts(Document("""{"$ref":"#/$defs/S"}""", was), Document("""{"$ref":"#/$defs/S"}""", now)));

        static string Document(string first, string second) =>
            $$$"""{"$defs":{{{Definitions}}},"properties":{"first":{{{first}}},"second":{{{second}}}}}""";
    }

    [Fact]
    public void ASchemaThatUsesItself_IsComparedOnce()
    {
        const string Released = """{"$defs":{"Node":{"properties":{"next":{"$ref":"#/$defs/Node"},"id":{"type":"string"}}}},"properties":{"root":{"$ref":"#/$defs/Node"}}}""";

        ContractChange change = Assert.Single(Changes(Released, Released.Replace("string", "integer", StringComparison.Ordinal), Flow.Answer));

        Assert.Equal("Node (answer).id: the type is `integer`, before `string`.", change.ToString());
        Assert.Equal("id", change.Name);
    }

    [Theory]
    [InlineData("""{"dependentRequired":{}}""")]
    [InlineData("""{"$ref":"#/$defs/S","readOnly":true}""")]
    [InlineData("""{"allOf":[{"maximum":5},{"maximum":10}]}""")]
    public void AKeywordWithoutARule_IsAnError(string schema) =>
        Assert.Throws<NotSupportedException>(() => Verdicts("""{"$defs":{"S":{}},"properties":{"a":{}}}""", $$$"""{"$defs":{"S":{}},"properties":{"a":{{{schema}}}}}"""));

    [Fact]
    public void AnExpandedSchema_NeedsNoDocument_AndKeepsTheNamesOfItsMembers()
    {
        JsonObject document = JsonNode.Parse("""{"definitions":{"text":{"type":"string","description":"Prose."}}}""")!.AsObject();
        JsonNode schema = JsonNode.Parse("""{"title":"Prose.","properties":{"title":{"$ref":"#/definitions/text"},"tags":{"type":"array"}}}""")!;

        Assert.Equal("""{"properties":{"tags":{"type":"array"},"title":{"type":"string"}}}""", SchemaComparison.Expand(schema, document).ToJsonString());
    }

    private static string Verdicts(string was, string now) => string.Concat(new[] { Flow.Request, Flow.Answer, Flow.Setting }.Select(flow =>
    {
        List<ContractChange> changes = Changes(was, now, flow);

        return changes.Count == 0 ? '-' : changes.Any(change => change.IsBreaking) ? 'B' : 'c';
    }));

    private static List<ContractChange> Changes(string was, string now, Flow flow)
    {
        List<ContractChange> changes = [];
        JsonObject before = JsonNode.Parse(was)!.AsObject();
        JsonObject after = JsonNode.Parse(now)!.AsObject();
        new SchemaComparison(before, after, changes).Compare("place", "name", before, after, flow);

        return changes;
    }
}
