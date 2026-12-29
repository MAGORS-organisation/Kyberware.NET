using System.Text.Json;

using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Each error of the control plane has one problem type, also an error that the framework answers by itself.
/// </summary>
public sealed class ProblemDocumentTests
{
    [Theory]
    [InlineData(400, ProblemCodes.ValidationFailed, "The request failed validation.")]
    [InlineData(401, ProblemCodes.Unauthorized, "Unauthorized")]
    [InlineData(403, ProblemCodes.Forbidden, "Forbidden")]
    [InlineData(404, ProblemCodes.NotFound, "Not Found")]
    [InlineData(405, ProblemCodes.MethodNotAllowed, "Method Not Allowed")]
    [InlineData(408, "about:blank", "Request Timeout")]
    [InlineData(413, ProblemCodes.PayloadTooLarge, "Content Too Large")]
    [InlineData(415, ProblemCodes.UnsupportedMediaType, "Unsupported Media Type")]
    [InlineData(429, ProblemCodes.RateLimited, "Too Many Requests")]
    [InlineData(500, ProblemCodes.InternalError, "Internal Server Error")]
    [InlineData(502, ProblemCodes.InternalError, "Internal Server Error")]
    [InlineData(503, ProblemCodes.DependencyUnavailable, "Service Unavailable")]
    public async Task AStatusWithoutADocument_GetsTheTypeOfItsCause(int status, string type, string title)
    {
        // A browser accepts only HTML. It gets the same document, and not a text of the framework.
        foreach (string accept in (string[])["application/json", "*/*", "text/html"])
        {
            DefaultHttpContext http = ControlCore.Request(HttpMethods.Get, "/api/v1/links");
            http.Request.Headers.Accept = accept;

            await KyberwareProblem.ForStatus(status).ExecuteAsync(http);

            JsonElement document = ControlCore.AnswerOf(http);
            Assert.Equal(status, http.Response.StatusCode);
            Assert.StartsWith("application/problem+json", http.Response.ContentType, StringComparison.Ordinal);
            Assert.Equal(type, document.GetProperty("type").GetString());
            Assert.Equal(title, document.GetProperty("title").GetString());
            Assert.Equal(status, document.GetProperty("status").GetInt32());
            Assert.Equal(http.TraceIdentifier, document.GetProperty("trace_id").GetString());
            Assert.False(document.TryGetProperty("traceId", out _));
            Assert.Equal(status == 400, document.TryGetProperty("errors", out _));
        }
    }

    [Theory]
    [InlineData(429, "60")]
    [InlineData(503, "5")]
    [InlineData(409, "")]
    [InlineData(500, "")]
    public async Task AClient_LearnsHowLongItWaits(int status, string seconds)
    {
        IResult[] answers =
        [
            KyberwareProblem.ForStatus(status),
            KyberwareProblem.Create(status, ProblemCodes.TooManyStreams, "Our title", "Our detail"),
        ];

        foreach (IResult answer in answers)
        {
            DefaultHttpContext http = ControlCore.Request(HttpMethods.Get, "/api/v1/analytics/stream");

            await answer.ExecuteAsync(http);

            Assert.Equal(seconds, http.Response.Headers.RetryAfter.ToString());
        }
    }

    [Fact]
    public async Task ATimeThatTheCauseKnows_Stays()
    {
        DefaultHttpContext management = ControlCore.Request(HttpMethods.Get, "/api/v1/links");
        DefaultHttpContext sdk = ControlCore.Request(HttpMethods.Post, "/v1/resolve");
        DefaultHttpContext unknown = ControlCore.Request(HttpMethods.Post, "/v1/resolve");

        await KyberwareProblem.RateLimited(7, "Too many links.").ExecuteAsync(management);
        await AttributionProblem.RateLimited(TimeSpan.FromSeconds(6.2), "Too many calls.").ExecuteAsync(sdk);
        await AttributionProblem.RateLimited(retryAfter: null, "Too many calls.").ExecuteAsync(unknown);

        Assert.Equal("7", management.Response.Headers.RetryAfter.ToString());
        Assert.Equal("7", sdk.Response.Headers.RetryAfter.ToString());
        Assert.Equal("60", unknown.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task ADocumentOfAnSdkRoute_IsWrittenAlsoForAClientThatAcceptsOnlyHtml()
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Post, "/v1/resolve");
        http.Request.Headers.Accept = "text/html";

        await AttributionProblem.ClaimCodeInvalid("expired", "The code is too old.", canReissue: true).ExecuteAsync(http);

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.Equal(400, http.Response.StatusCode);
        Assert.Equal("application/problem+json", http.Response.ContentType);
        Assert.Equal(ProblemCodes.ClaimCodeInvalid, document.GetProperty("type").GetString());
        Assert.Equal("expired", document.GetProperty("reason").GetString());
        Assert.Equal(http.TraceIdentifier, document.GetProperty("trace_id").GetString());
    }

    [Fact]
    public async Task ADocumentOfTheControlPlane_StaysAsItIs()
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Post, "/api/v1/links");

        await KyberwareProblem
            .Create(400, ProblemCodes.ClaimCodeInvalid, "Our title", "Our detail", new Dictionary<string, object?> { ["reason"] = "expired" })
            .ExecuteAsync(http);

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.Equal(ProblemCodes.ClaimCodeInvalid, document.GetProperty("type").GetString());
        Assert.Equal("Our title", document.GetProperty("title").GetString());
        Assert.Equal("Our detail", document.GetProperty("detail").GetString());
        Assert.Equal("expired", document.GetProperty("reason").GetString());
        Assert.Equal(http.TraceIdentifier, document.GetProperty("trace_id").GetString());
        Assert.False(document.TryGetProperty("errors", out _));
    }

    [Theory]
    [InlineData("/api/v1/links", """{"body":["A text cannot be stored."]}""")]
    [InlineData("/v1/events", null)] // The SDKs know this document without the member.
    public async Task AValidationErrorThatNamesNoMember_IsAboutTheBody(string path, string? errors)
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Post, path);

        await KyberwareProblem.Create(400, ProblemCodes.ValidationFailed, "Our title", "A text cannot be stored.").ExecuteAsync(http);

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.Equal("A text cannot be stored.", document.GetProperty("detail").GetString());
        Assert.Equal(errors, document.TryGetProperty("errors", out JsonElement found) ? found.GetRawText() : null);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(20_000)]
    public async Task ADocument_NamesAtMost100WrongMembers(int wrong)
    {
        // The list of the request has no limit, and the control plane also stores the answer for an Idempotency-Key.
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Post, "/api/v1/apps");
        Dictionary<string, string[]> errors = Enumerable.Range(0, wrong).ToDictionary(item => $"domain_ids[{item}]", _ => (string[])["The domain does not exist."]);

        await KyberwareProblem.Validation(errors).ExecuteAsync(http);

        string[] named = [.. ControlCore.AnswerOf(http).GetProperty("errors").EnumerateObject().Select(error => error.Name)];
        Assert.Equal(Enumerable.Range(0, 100).Select(item => $"domain_ids[{item}]"), named);
    }

    [Fact]
    public async Task ADocumentOfTheFramework_LosesItsOwnTexts()
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Post, "/api/v1/links");
        http.Response.StatusCode = 400;

        await ControlCore.Services.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new HttpValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["$.tags"] = ["The JSON value could not be converted to System.Collections.Generic.IReadOnlyList`1[System.String]. Path: $.tags."],
            })
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Title = "One or more validation errors occurred.",
                Detail = "Failed to read parameter \"CreateLinkRequest request\" from the request body as JSON.",
            },
        });

        JsonElement document = ControlCore.AnswerOf(http);
        Assert.Equal(ProblemCodes.ValidationFailed, document.GetProperty("type").GetString());
        Assert.Equal("The request failed validation.", document.GetProperty("title").GetString());
        Assert.False(document.TryGetProperty("detail", out _));
        Assert.Equal(
            """{"tags":["The value does not have the correct type or form."]}""",
            document.GetProperty("errors").GetRawText());
    }

    [Fact]
    public async Task AServerError_SaysWhereItsCauseIs()
    {
        DefaultHttpContext http = ControlCore.Request(HttpMethods.Get, "/api/v1/links");

        // The exception handler of the framework makes such a document.
        await ControlCore.Services.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = 500, Detail = "NullReferenceException" },
        });

        Assert.Equal(
            "The request was not completed. trace_id finds the cause in the log of the server.",
            ControlCore.AnswerOf(http).GetProperty("detail").GetString());
    }
}
