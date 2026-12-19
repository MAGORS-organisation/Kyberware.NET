using System.Text.Json;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class YamlEmitterTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" leading space")]
    [InlineData("trailing space ")]
    [InlineData("yes")]
    [InlineData("No")]
    [InlineData("TRUE")]
    [InlineData("off")]
    [InlineData("y")]
    [InlineData("null")]
    [InlineData("~")]
    [InlineData("123")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData(".inf")]
    [InlineData(".NaN")]
    [InlineData("0x1F")]
    [InlineData("1_000")]
    [InlineData("2026-11-30")]
    [InlineData("- item")]
    [InlineData("? key")]
    [InlineData(": value")]
    [InlineData("#comment")]
    [InlineData("text #comment")]
    [InlineData("key: value")]
    [InlineData("ends with colon:")]
    [InlineData("[list]")]
    [InlineData("{map}")]
    [InlineData(",comma")]
    [InlineData("*alias")]
    [InlineData("&anchor")]
    [InlineData("!tag")]
    [InlineData("|literal")]
    [InlineData(">folded")]
    [InlineData("%directive")]
    [InlineData("@reserved")]
    [InlineData("`reserved")]
    [InlineData("'single")]
    [InlineData("\"double")]
    [InlineData("line1\nline2")]
    [InlineData("tab\there")]
    [InlineData("<<")]
    public void Strings_a_parser_would_misread_are_quoted(string value)
    {
        Assert.True(YamlEmitter.NeedsQuotes(value));
        Assert.StartsWith("\"", YamlEmitter.FormatString(value), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("opt_in")]
    [InlineData("kyberware_abc12345")]
    [InlineData("https://go.example.com/a?b=c&d=e")]
    [InlineData("a:b")]
    [InlineData("a#b")]
    [InlineData("x]")]
    [InlineData("he said \"hi\"")]
    [InlineData("back\\slash")]
    [InlineData("café")]
    public void Ordinary_strings_stay_plain(string value)
    {
        Assert.False(YamlEmitter.NeedsQuotes(value));
        Assert.Equal(value, YamlEmitter.FormatString(value));
    }

    [Fact]
    public void Quoted_strings_escape_backslash_quote_and_control_characters()
    {
        string value = "a\\b\"c\nd\te" + (char)0x1B + "f";

        string expected = "\"a\\\\b\\\"c\\nd\\te\\" + "u001Bf\"";
        Assert.Equal(expected, YamlEmitter.FormatString(value));
    }

    [Fact]
    public void Nested_objects_and_lists_use_two_space_indentation()
    {
        string json = """
            {
              "name": "Acme",
              "tags": ["a", "b"],
              "owner": { "id": 7, "roles": [] },
              "links": [ { "slug": "x", "clicks": 1 }, { "slug": "y", "meta": {} } ],
              "matrix": [[1, 2], [3]],
              "note": null,
              "active": false
            }
            """;

        string expected = OutputSamples.Text(
            "name: Acme",
            "tags:",
            "  - a",
            "  - b",
            "owner:",
            "  id: 7",
            "  roles: []",
            "links:",
            "  - slug: x",
            "    clicks: 1",
            "  - slug: \"y\"",
            "    meta: {}",
            "matrix:",
            "  - - 1",
            "    - 2",
            "  - - 3",
            "note: null",
            "active: false");
        Assert.Equal(expected, Emit(json));
    }

    [Fact]
    public void Keys_are_quoted_like_values()
    {
        string expected = OutputSamples.Text(
            "\"1\": one",
            "\"key: x\": 2",
            "\"y\": 3",
            "utm_source: mail");
        Assert.Equal(expected, Emit("""{ "1": "one", "key: x": 2, "y": 3, "utm_source": "mail" }"""));
    }

    [Fact]
    public void Numbers_booleans_and_null_keep_their_json_tokens()
    {
        string expected = OutputSamples.Text("- 42", "- -1.5e3", "- true", "- null", "- \"42\"");
        Assert.Equal(expected, Emit("""[42, -1.5e3, true, null, "42"]"""));
    }

    [Theory]
    [InlineData("[]", "[]\n")]
    [InlineData("{}", "{}\n")]
    [InlineData("\"text\"", "text\n")]
    [InlineData("\"\"", "\"\"\n")]
    [InlineData("3", "3\n")]
    public void Top_level_scalars_and_empty_containers_are_one_line(string json, string expected)
    {
        Assert.Equal(expected, Emit(json));
    }

    [Fact]
    public void Output_is_deterministic()
    {
        string json = """{ "b": 1, "a": [ { "z": 1, "w": 2 } ] }""";

        Assert.Equal(Emit(json), Emit(json));
        Assert.Equal("b: 1\na:\n  - z: 1\n    w: 2\n", Emit(json));
    }

    private static string Emit(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return YamlEmitter.Emit(document.RootElement);
    }
}
