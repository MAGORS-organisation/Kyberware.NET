using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RulesFileTests
{
    [Fact]
    public void Valid_file_gives_its_rules_without_advice()
    {
        RulesFileResult result = RulesFile.ParseOrThrow(RuleSamples.AutumnYaml, "rules.yaml");

        Assert.True(RuleEquality.Same(RuleSamples.Autumn(), result.Rules));
        Assert.Empty(result.Advice);
    }

    [Fact]
    public void Advice_is_returned_and_does_not_stop_the_file()
    {
        const string yaml = """
            rules:
              - id: sk
                when: {language: [sk-SK], country: [" SK"]}
                then: {action: web, url: "https://example.com/sk"}
              - id: default
                then: {action: web, url: "https://example.com"}
            """;

        RulesFileResult result = RulesFile.ParseOrThrow(yaml, "rules.yaml");

        Assert.Equal(2, result.Rules.Count);
        Assert.Equal(
            [
                "Rule 1 \"sk\" · when.language[0] (line 3): Only the language part counts: \"sk-SK\" matches every sk client. Write sk.",
                "Rule 1 \"sk\" · when.country[0] (line 3): \" SK\" has spaces around it; the edge ignores them. Remove them.",
            ],
            result.Advice.Select(problem => RuleProblemFormatter.Format(problem, result.Rules)));
        Assert.All(result.Advice, problem => Assert.Equal(RuleProblemSource.Advice, problem.Source));
    }

    [Fact]
    public void Problems_stop_the_command_with_one_line_each()
    {
        const string yaml = """
            rules:
              - id: cz
                when:
                  country: [CZE]
                then: {action: web, url: "https://example.com/cz"}
              - id: ios
                when: {platform: [ios]}
                then: {action: app_or_store}
            """;

        CliException exception = Assert.Throws<CliException>(() => RulesFile.ParseOrThrow(yaml, "rules.yaml"));

        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
        Assert.Equal(
            "The rules in rules.yaml are not valid:\n"
            + "Rules (line 1): A default rule is required: exactly one rule must omit \"when\" so that every client resolves to a target.\n"
            + "Rule 1 \"cz\" · when.country[0] (line 4): \"CZE\" is not an ISO 3166-1 alpha-2 country code such as \"SK\". Use CZ.\n"
            + "Rule 2 \"ios\" · then.store_url (line 8): The \"app_or_store\" and \"store_only\" actions require an absolute http or https store_url.",
            exception.Message);
    }

    [Fact]
    public void Read_problems_stop_the_command_before_validation()
    {
        CliException exception = Assert.Throws<CliException>(
            () => RulesFile.ParseOrThrow("rules:\n  - id: a\n    colour: red\n    then: {action: web}\n", "-"));

        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
        Assert.Equal(
            "The rules in - are not valid:\nRule 1 · colour (line 3): Unknown field \"colour\". Allowed here: id, when, then.",
            exception.Message);
    }

    [Theory]
    [InlineData("rules: []\n")]
    [InlineData("rules:\n")]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    public void File_without_rules_is_refused_for_a_link(string yaml)
    {
        CliException exception = Assert.Throws<CliException>(() => RulesFile.ParseOrThrow(yaml, "rules.yaml"));

        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
        Assert.Equal("The rules file holds no rules. Leave out --rules-file to get one web rule to the target URL.", exception.Message);
    }

    [Theory]
    [InlineData("rules: []\n")]
    [InlineData("")]
    public void File_without_rules_means_no_rules_for_a_template(string yaml)
    {
        RulesFileResult result = RulesFile.ParseOrThrow(yaml, "rules.yaml", allowEmpty: true);

        Assert.Empty(result.Rules);
        Assert.Empty(result.Advice);
    }

    [Fact]
    public void Template_rules_are_still_checked()
    {
        RoutingRule[] rules = [RuleSamples.Web("only", new RuleCondition { Platform = ["ios"] })];
        string yaml = RulesYaml.Write(rules, []);

        CliException exception = Assert.Throws<CliException>(() => RulesFile.ParseOrThrow(yaml, "template.yaml", allowEmpty: true));

        Assert.StartsWith("The rules in template.yaml are not valid:\nRules (line 1): A default rule is required", exception.Message, StringComparison.Ordinal);
    }
}
