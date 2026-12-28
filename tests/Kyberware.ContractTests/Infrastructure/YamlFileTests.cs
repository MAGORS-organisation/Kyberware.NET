namespace Kyberware.ContractTests.Infrastructure;

/// <summary>What <see cref="YamlFile"/> reads, and that it refuses the rest.</summary>
public sealed class YamlFileTests
{
    [Fact]
    public void TheFormsOfTheDeployFiles_AreRead()
    {
        JsonObject read = YamlFile.Parse(
            """
            # A comment
            x-common: &common
              restart: always   # and one behind a value
              image: a
            x-text: &text
              "Host=${HOST:-db};Password=a # b"
            services:
              edge:
                <<: *common
                image: b
                environment:
                  A: *text
                  "B.c/d": 'it''s'
                  E: don't
                  F:
                ports:
                  - "80:80"
                  - 443:443
                test: ["CMD", "a \"b\" # c"]
                nothing: []
              control:
                rules:
                - from: a
                  to:
                    - b
                -
                  from: c
                url: http://x/#y
            """);

        JsonNode wanted = JsonNode.Parse(
            """
            {
              "x-common": { "restart": "always", "image": "a" },
              "x-text": "Host=${HOST:-db};Password=a # b",
              "services": {
                "edge": {
                  "image": "b",
                  "environment": { "A": "Host=${HOST:-db};Password=a # b", "B.c/d": "it's", "E": "don't", "F": "" },
                  "ports": ["80:80", "443:443"],
                  "test": ["CMD", "a \"b\" # c"],
                  "nothing": [],
                  "restart": "always"
                },
                "control": { "rules": [{ "from": "a", "to": ["b"] }, { "from": "c" }], "url": "http://x/#y" }
              }
            }
            """)!;

        Assert.Equal(wanted.ToJsonString(), read.ToJsonString());
    }

    [Theory]
    [InlineData("a: |\n  text", 1)]
    [InlineData("a: >-\n  text", 1)]
    [InlineData("a: text\n  goes on", 2)]
    [InlineData("a: [b, c]", 1)]
    [InlineData("a: 'b", 1)]
    [InlineData("a: *unknown", 1)]
    [InlineData("a: !tag b", 1)]
    [InlineData("a: 1\na: 2", 2)]
    [InlineData("a:\n    b: 1\n  c: 2", 3)]
    [InlineData("---\na: 1", 1)]
    [InlineData("? a\n: b", 1)]
    [InlineData("- a", 1)]
    public void AnotherForm_IsAnError_ThatNamesTheLine(string text, int line)
    {
        NotSupportedException refusal = Assert.Throws<NotSupportedException>(() => YamlFile.Parse(text));

        Assert.Contains($"line {line}:", refusal.Message, StringComparison.Ordinal);
    }
}
