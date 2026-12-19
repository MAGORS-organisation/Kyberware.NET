using System.Text.Json;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class JsonDisplayTests
{
    [Theory]
    [InlineData("consent_mode", "Consent mode")]
    [InlineData("id", "Id")]
    [InlineData("created_at", "Created at")]
    [InlineData("", "")]
    public void Member_names_become_readable_labels(string name, string expected)
    {
        Assert.Equal(expected, JsonDisplay.Label(name));
    }

    [Fact]
    public void Table_text_joins_scalar_lists_and_keeps_nested_values_as_compact_json()
    {
        using JsonDocument document = JsonDocument.Parse("""{ "tags": ["a", "b"], "meta": { "k": "x&y" }, "none": [], "n": null }""");
        JsonElement root = document.RootElement;

        Assert.Equal("a, b", JsonDisplay.ForTable(root.GetProperty("tags")));
        Assert.Equal("""{"k":"x&y"}""", JsonDisplay.ForTable(root.GetProperty("meta")));
        Assert.Null(JsonDisplay.ForTable(root.GetProperty("none")));
        Assert.Null(JsonDisplay.ForTable(root.GetProperty("n")));
    }

    [Fact]
    public void A_list_of_objects_tabulates_with_the_union_of_member_names()
    {
        using JsonDocument document = JsonDocument.Parse("""[ { "a": 1, "b": "x" }, { "b": "y", "c": true } ]""");

        (IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows) = JsonDisplay.Tabulate(document.RootElement);

        Assert.Equal(new[] { "a", "b", "c" }, headers);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new string?[] { "1", "x", null }, rows[0]);
        Assert.Equal(new string?[] { null, "y", "true" }, rows[1]);
    }

    [Fact]
    public void Tabulate_neutralizes_strings_and_nested_values_and_keeps_numbers_and_booleans()
    {
        using JsonDocument document = JsonDocument.Parse(
            """{ "n": -5, "r": -0.5, "b": false, "s": "-x", "list": ["a;=b"], "o": { "k": "@" }, "z": null, "plain": "x;y" }""");

        (IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows) = JsonDisplay.Tabulate(document.RootElement);

        Assert.Equal(new[] { "n", "r", "b", "s", "list", "o", "z", "plain" }, headers);
        Assert.Equal(new string?[] { "-5", "-0.5", "false", "'-x", """["a;'=b"]""", """{"k":"@"}""", null, "x;y" }, Assert.Single(rows));
    }

    [Fact]
    public void Tabulate_neutralizes_a_scalar_string_document_and_keeps_a_number()
    {
        using JsonDocument strings = JsonDocument.Parse("""["=1", 2, "-3"]""");
        using JsonDocument number = JsonDocument.Parse("-7");

        (IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows) = JsonDisplay.Tabulate(strings.RootElement);

        Assert.Equal(new[] { JsonDisplay.ValueHeader }, headers);
        Assert.Equal(["'=1", "2", "'-3"], rows.Select(row => Assert.Single(row)));
        Assert.Equal("-7", Assert.Single(Assert.Single(JsonDisplay.Tabulate(number.RootElement).Rows)));
    }
}
