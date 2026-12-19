using System.Text;
using System.Text.Json;
using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

public sealed class ApiProblemTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n ")]
    [InlineData("not json")]
    [InlineData("<html><body>Bad Gateway</body></html>")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    [InlineData("{\"type\": ")]
    public void Bodies_that_are_not_a_json_object_hold_no_problem(string? body)
    {
        Assert.Null(ApiProblem.TryParse(body));
    }

    [Fact]
    public void An_empty_byte_body_holds_no_problem()
    {
        Assert.Null(ApiProblem.TryParse(ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void Standard_members_are_read()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/slug-taken","title":"Slug taken","status":409,"detail":"The slug is in use.","instance":"/api/v1/links","trace_id":"t-1"}""");

        Assert.NotNull(problem);
        Assert.Equal(ProblemCodes.SlugTaken, problem.Type);
        Assert.Equal("Slug taken", problem.Title);
        Assert.Equal(409, problem.Status);
        Assert.Equal("The slug is in use.", problem.Detail);
        Assert.Equal("t-1", problem.TraceId);
        Assert.Empty(problem.Errors);
        Assert.Equal("/api/v1/links", problem.GetExtensionString("instance"));
    }

    [Fact]
    public void A_body_with_a_byte_order_mark_is_read()
    {
        byte[] body = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"type":"https://kyberware.net/problems/app-taken","status":409}""")];

        ApiProblem? problem = ApiProblem.TryParse(body);

        Assert.NotNull(problem);
        Assert.Equal(ProblemCodes.AppTaken, problem.Type);
    }

    [Fact]
    public void The_snake_case_trace_id_wins_over_the_framework_trace_id()
    {
        ApiProblem? both = ApiProblem.TryParse("""{"status":401,"traceId":"framework","trace_id":"kyberware"}""");
        ApiProblem? camel = ApiProblem.TryParse("""{"status":401,"traceId":"framework"}""");

        Assert.NotNull(both);
        Assert.Equal("kyberware", both.TraceId);
        Assert.Equal("framework", camel?.TraceId);
        Assert.False(both.Extensions.TryGetValue("traceId", out _));
    }

    [Fact]
    public void Members_of_the_wrong_kind_are_treated_as_absent()
    {
        ApiProblem? problem = ApiProblem.TryParse("""{"type":42,"title":null,"status":"400","detail":{"a":1},"trace_id":7}""");

        Assert.NotNull(problem);
        Assert.Null(problem.Type);
        Assert.Null(problem.Title);
        Assert.Null(problem.Status);
        Assert.Null(problem.Detail);
        Assert.Null(problem.TraceId);
    }

    [Fact]
    public void Errors_map_each_field_to_its_messages()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """
            {"type":"https://kyberware.net/problems/validation-failed","status":400,
             "errors":{"routing_rules[0].then.url":["The URL is not absolute.","The URL is too long."],
                       "slug":"A single message.","credentials":[],"Idempotency-Key":[null,"Too long."],"limit":[5]}}
            """);

        Assert.NotNull(problem);
        Assert.Equal(new[] { "The URL is not absolute.", "The URL is too long." }, problem.Errors["routing_rules[0].then.url"]);
        Assert.Equal(new[] { "A single message." }, problem.Errors["slug"]);
        Assert.False(problem.Errors.TryGetValue("credentials", out _));
        Assert.Equal(new[] { "Too long." }, problem.Errors["Idempotency-Key"]);
        Assert.Equal(new[] { "5" }, problem.Errors["limit"]);
        Assert.False(problem.Extensions.TryGetValue("errors", out _));
    }

    [Fact]
    public void Errors_that_are_not_an_object_are_kept_as_an_extension()
    {
        ApiProblem? problem = ApiProblem.TryParse("""{"status":400,"errors":["one","two"]}""");

        Assert.NotNull(problem);
        Assert.Empty(problem.Errors);
        Assert.Equal(JsonValueKind.Array, problem.Extensions["errors"].ValueKind);
    }

    [Fact]
    public void Extensions_outlive_the_parsed_document()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/claim-code-invalid","status":400,"reason":"expired","can_reissue":true,"limits":{"per_hour":5}}""");

        Assert.NotNull(problem);
        Assert.Equal("expired", problem.GetExtensionString("reason"));
        Assert.True(problem.GetExtensionBoolean("can_reissue"));
        Assert.Null(problem.GetExtensionString("can_reissue"));
        Assert.Null(problem.GetExtensionBoolean("reason"));
        Assert.Null(problem.GetExtensionString("missing"));
        Assert.Equal(5, problem.Extensions["limits"].GetProperty("per_hour").GetInt32());
    }

    [Fact]
    public void An_empty_object_is_a_problem_without_members()
    {
        ApiProblem? problem = ApiProblem.TryParse("{}");

        Assert.NotNull(problem);
        Assert.Null(problem.Type);
        Assert.Null(problem.Status);
        Assert.Empty(problem.Errors);
        Assert.Empty(problem.Extensions);
    }
}
