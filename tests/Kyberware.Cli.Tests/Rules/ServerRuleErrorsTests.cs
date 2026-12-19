using Kyberware.Cli.Http;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Rules;

public sealed class ServerRuleErrorsTests
{
    [Fact]
    public void Field_errors_lose_the_routing_prefix_and_find_their_line()
    {
        RulesSourceMap map = RulesYaml.Read(RuleSamples.AutumnYaml).SourceMap;
        ApiProblem problem = Problem(
            ProblemCodes.InvalidRoutingRules,
            ("routing_rules[1].then.store_url", ["The target was refused.", "Second message."]),
            ("routing_rules", ["Exactly one default rule is allowed; 2 rules omit \"when\"."]));

        IReadOnlyList<RuleProblem> problems = ServerRuleErrors.FromProblem(problem, map);

        Assert.Equal(
            [
                new RuleProblem("rules", "Exactly one default rule is allowed; 2 rules omit \"when\".", 1, 1, RuleProblemSource.Server),
                new RuleProblem("rules[1].then.store_url", "The target was refused.", 19, 7, RuleProblemSource.Server),
                new RuleProblem("rules[1].then.store_url", "Second message.", 19, 7, RuleProblemSource.Server),
            ],
            problems);
    }

    [Fact]
    public void Other_field_errors_keep_their_name()
    {
        ApiProblem problem = Problem(ProblemCodes.UnsafeTarget, ("target_url", ["The target is on a block list."]));

        RuleProblem result = Assert.Single(ServerRuleErrors.FromProblem(problem, null));

        Assert.Equal(new RuleProblem("target_url", "The target is on a block list.", null, null, RuleProblemSource.Server), result);
    }

    [Theory]
    [InlineData("The link is too large for the resolve index.", "Too large.", "The link is too large for the resolve index.")]
    [InlineData(null, "Too large.", "Too large.")]
    [InlineData(" ", null, "The server refused the rules.")]
    public void Answer_without_field_errors_is_one_problem_about_the_whole_list(string? detail, string? title, string expected)
    {
        ApiProblem problem = new() { Type = ProblemCodes.LinkTooLarge, Status = 422, Detail = detail, Title = title };

        RuleProblem result = Assert.Single(ServerRuleErrors.FromProblem(problem, RulesYaml.Read(RuleSamples.AutumnYaml).SourceMap));

        Assert.Equal(new RuleProblem("rules", expected, 1, 1, RuleProblemSource.Server), result);
    }

    [Theory]
    [InlineData(400, "https://kyberware.net/problems/invalid-routing-rules", "routing_rules[0].then.url", true)]
    [InlineData(400, "https://kyberware.net/problems/missing-default-rule", "routing_rules", true)]
    [InlineData(422, "https://kyberware.net/problems/unsafe-target", "routing_rules[2].then.store_url", true)]
    [InlineData(400, "https://kyberware.net/problems/validation-failed", "routing_rules[0].when.ab", true)]
    [InlineData(422, "https://kyberware.net/problems/unsafe-target", "target_url", false)]
    [InlineData(422, "https://kyberware.net/problems/unsafe-target", "expired_url", false)]
    [InlineData(400, "https://kyberware.net/problems/validation-failed", "title", false)]
    [InlineData(409, "https://kyberware.net/problems/invalid-routing-rules", "routing_rules", false)]
    [InlineData(400, "https://kyberware.net/problems/missing-default-rule", null, true)]
    [InlineData(400, "https://kyberware.net/problems/invalid-routing-rules", null, true)]
    [InlineData(422, "https://kyberware.net/problems/link-too-large", null, true)]
    [InlineData(422, "https://kyberware.net/problems/unsafe-target", null, false)]
    [InlineData(400, "https://kyberware.net/problems/validation-failed", null, false)]
    public void Rule_problems_are_the_answers_the_rules_editor_can_fix(int status, string type, string? key, bool expected)
    {
        ApiProblem problem = key is null ? new ApiProblem { Type = type, Status = status } : Problem(type, (key, ["Message."]));

        Assert.Equal(expected, ServerRuleErrors.IsRuleProblem(Refusal(status, problem)));
    }

    [Fact]
    public void Answer_without_a_problem_document_is_not_a_rule_problem()
    {
        Assert.False(ServerRuleErrors.IsRuleProblem(Refusal(400, null)));
    }

    [Fact]
    public void Refused_stored_target_gets_the_edit_hint()
    {
        KyberwareApiException exception = Refusal(422, Problem(ProblemCodes.UnsafeTarget, ("target_url", ["Blocked."])));

        Assert.Equal(
            "The link's stored target URL no longer passes the safety check. Change it with `kyberware links edit autumn --target-url <url>`.",
            ServerRuleErrors.TargetHint(exception, "autumn"));
    }

    [Fact]
    public void Refused_stored_expired_url_gets_the_edit_hint()
    {
        KyberwareApiException exception = Refusal(422, Problem(ProblemCodes.UnsafeTarget, ("expired_url", ["Blocked."])));

        Assert.Equal(
            "The link's stored expired URL no longer passes the safety check. Change it with `kyberware links edit go.example.com/autumn --expired-url <url>`.",
            ServerRuleErrors.TargetHint(exception, "go.example.com/autumn"));
    }

    [Fact]
    public void Other_refusals_get_no_target_hint()
    {
        Assert.Null(ServerRuleErrors.TargetHint(
            Refusal(422, Problem(ProblemCodes.UnsafeTarget, ("routing_rules[0].then.url", ["Blocked."]))), "autumn"));
        Assert.Null(ServerRuleErrors.TargetHint(
            Refusal(400, Problem(ProblemCodes.ValidationFailed, ("target_url", ["Required."]))), "autumn"));
        Assert.Null(ServerRuleErrors.TargetHint(Refusal(500, null), "autumn"));
    }

    private static ApiProblem Problem(string type, params (string Key, string[] Messages)[] errors) => new()
    {
        Type = type,
        Status = 400,
        Detail = "Detail.",
        Errors = errors.ToDictionary(error => error.Key, error => (IReadOnlyList<string>)error.Messages, StringComparer.Ordinal),
    };

    private static KyberwareApiException Refusal(int status, ApiProblem? problem) =>
        new("PATCH", "/api/v1/links/7319422148110589953", status, problem, null);
}
