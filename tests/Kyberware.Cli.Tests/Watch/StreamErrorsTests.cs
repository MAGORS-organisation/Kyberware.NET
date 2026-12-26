using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Watch;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Watch;

public sealed class StreamErrorsTests
{
    // ---------------------------------------------------------------------------------------------
    // Transient: what a session recovers from
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_failure_without_an_answer_is_transient_with_the_first_line_of_its_message()
    {
        CliException failure = new(
            "Cannot reach the Kyberware server at https://kyberware.example.com: the request timed out.\nMore detail.",
            ExitCodes.ServerError,
            "Check the network.");

        StreamFailure? transient = StreamErrors.Transient(failure);

        Assert.Equal(
            new StreamFailure(
                StreamFailureKind.NoAnswer,
                "Cannot reach the Kyberware server at https://kyberware.example.com: the request timed out.",
                null),
            transient);
    }

    [Fact]
    public void Unreadable_events_are_transient_with_the_e6_text()
    {
        StreamFailure? transient = StreamErrors.Transient(StreamErrors.Unreadable());

        Assert.Equal(new StreamFailure(StreamFailureKind.NoAnswer, WatchTexts.Unreadable, null), transient);
    }

    [Fact]
    public void A_redirect_ends_the_session()
    {
        CliException redirect = new("The server redirected the request.", ExitCodes.ServerError) { IsRedirect = true };

        Assert.Null(StreamErrors.Transient(redirect));
    }

    [Fact]
    public void A_server_that_is_too_old_ends_the_session()
    {
        CliException tooOld = new("This server is too old for this CLI client.", ExitCodes.ServerError) { IsServerTooOld = true };

        Assert.Null(StreamErrors.Transient(tooOld));
        Assert.Same(tooOld, StreamErrors.Fatal(tooOld, TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(ExitCodes.Unauthorized)]
    [InlineData(ExitCodes.InvalidData)]
    [InlineData(ExitCodes.Usage)]
    [InlineData(ExitCodes.NotFound)]
    public void A_sign_in_that_ended_or_failed_its_checks_ends_the_session(int exitCode)
    {
        Assert.Null(StreamErrors.Transient(new CliException("The sign-in ended.", exitCode)));
    }

    [Fact]
    public void Too_many_streams_are_transient_with_their_own_reason()
    {
        StreamFailure? transient = StreamErrors.Transient(Answer(429, ProblemCodes.TooManyStreams));

        Assert.Equal(new StreamFailure(StreamFailureKind.TooManyStreams, "Too many live statistics streams are open for this workspace.", null), transient);
    }

    [Fact]
    public void A_rate_limit_is_transient_and_carries_its_retry_after()
    {
        StreamFailure? transient = StreamErrors.Transient(
            Answer(429, ProblemCodes.Base + "rate-limited", TimeSpan.FromSeconds(45)));

        Assert.Equal(
            new StreamFailure(StreamFailureKind.RateLimited, "The server's rate limit was reached.", TimeSpan.FromSeconds(45)),
            transient);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public void A_timeout_or_a_server_failure_is_transient_with_its_status(int status)
    {
        StreamFailure? transient = StreamErrors.Transient(Answer(status, null, TimeSpan.FromSeconds(5)));

        Assert.Equal(
            new StreamFailure(
                StreamFailureKind.HttpStatus,
                string.Create(CultureInfo.InvariantCulture, $"The server answered HTTP {status}."),
                TimeSpan.FromSeconds(5)),
            transient);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(409)]
    [InlineData(410)]
    [InlineData(415)]
    [InlineData(422)]
    public void Other_answers_end_the_session(int status)
    {
        Assert.Null(StreamErrors.Transient(Answer(status, null)));
    }

    [Fact]
    public void A_body_that_broke_off_is_transient()
    {
        StreamFailure dropped = new(StreamFailureKind.Dropped, "The live stream broke off.", null);

        Assert.Equal(dropped, StreamErrors.Transient(new IOException("The connection broke off.")));
        Assert.Equal(dropped, StreamErrors.Transient(new HttpRequestException("The response ended.")));
        Assert.Equal(dropped, StreamErrors.Transient(new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.")));
    }

    [Fact]
    public void Anything_else_ends_the_session()
    {
        Assert.Null(StreamErrors.Transient(new InvalidOperationException("A bug.")));
    }

    // ---------------------------------------------------------------------------------------------
    // Fatal: what the command ends with
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_missing_stream_is_e1()
    {
        KyberwareApiException answer = Answer(404, null);

        Exception fatal = StreamErrors.Fatal(answer, TimeSpan.FromMinutes(1));

        CliException error = Assert.IsType<CliException>(fatal);
        Assert.Equal("This server has no live statistics stream.", error.Message);
        Assert.Equal("Use `kyberware stats summary` for the numbers of a period, or update the Kyberware server.", error.Hint);
        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Same(answer, error.InnerException);
    }

    [Fact]
    public void A_refused_permission_is_access_denied_for_statistics()
    {
        KyberwareApiException answer = Answer(403, null);

        CliException error = Assert.IsType<CliException>(StreamErrors.Fatal(answer, TimeSpan.FromMinutes(1)));

        Assert.Equal("This API key may not read statistics: that needs a key with the analytics:read scope.", error.Message);
        Assert.Equal(AccessDenied.Hint, error.Hint);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Same(answer, error.InnerException);
        Assert.NotNull(error.Access);
    }

    [Theory]
    [InlineData(60, "1 minute")]
    [InlineData(900, "15 minutes")]
    [InlineData(3600, "1 hour")]
    public void A_refused_window_is_e3_with_the_window(int windowSeconds, string window)
    {
        KyberwareApiException answer = Answer(400, ProblemCodes.Base + "validation-failed", errors: "from");

        CliException error = Assert.IsType<CliException>(StreamErrors.Fatal(answer, TimeSpan.FromSeconds(windowSeconds)));

        Assert.Equal(
            "This computer's clock is ahead of the server's by more than " + window + ", so the server refused the window.",
            error.Message);
        Assert.Equal("Set this computer's clock right, or give a longer --last.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Same(answer, error.InnerException);
    }

    [Fact]
    public void Too_many_streams_are_e4_without_the_servers_detail()
    {
        KyberwareApiException answer = Answer(429, ProblemCodes.TooManyStreams);

        CliException error = Assert.IsType<CliException>(StreamErrors.Fatal(answer, TimeSpan.FromMinutes(1)));

        Assert.Equal("Too many live statistics streams are open for this workspace.", error.Message);
        Assert.Equal(
            "Close another `kyberware watch` or a dashboard with live numbers, then run the command again.",
            error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Same(answer, error.InnerException);
        Assert.DoesNotContain("tenant", error.Message + error.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(400)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(503)]
    public void Other_answers_are_left_to_the_translator(int status)
    {
        KyberwareApiException answer = Answer(status, status == 400 ? ProblemCodes.Base + "validation-failed" : null, errors: status == 400 ? "platform" : null);

        Assert.Same(answer, StreamErrors.Fatal(answer, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void A_worded_failure_stays_as_it_is()
    {
        CliException failure = new("Cannot reach the Kyberware server.", ExitCodes.ServerError);

        Assert.Same(failure, StreamErrors.Fatal(failure, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void The_from_error_is_recognized_by_its_field()
    {
        Assert.True(StreamErrors.IsFromError(Answer(400, null, errors: "from")));
        Assert.False(StreamErrors.IsFromError(Answer(400, null, errors: "to")));
        Assert.False(StreamErrors.IsFromError(Answer(400, null)));
        Assert.False(StreamErrors.IsFromError(Answer(422, null, errors: "from")));
    }

    // ---------------------------------------------------------------------------------------------
    // The other texts
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_closed_stream_and_a_stalled_one_have_their_reasons()
    {
        Assert.Equal(new StreamFailure(StreamFailureKind.Closed, "The server closed the live stream.", null), StreamErrors.Closed());
        Assert.Equal(
            new StreamFailure(StreamFailureKind.Stalled, "No news from the server for 30 seconds.", null),
            StreamErrors.Stalled(TimeSpan.FromSeconds(30)));
        Assert.Equal("No news from the server for 195 seconds.", StreamErrors.Stalled(TimeSpan.FromSeconds(195)).Reason);
    }

    [Fact]
    public void Unreadable_is_e6_with_the_version_hint()
    {
        CliException error = StreamErrors.Unreadable();

        Assert.Equal("The server sent live statistics that this version of the Kyberware CLI cannot read.", error.Message);
        Assert.Equal("Install the Kyberware CLI release that matches the server's version.", error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    [Theory]
    [InlineData("the server closed it")]
    [InlineData("it broke off")]
    [InlineData("nothing arrived for 30 seconds")]
    public void The_first_numbers_missing_is_e7_with_its_cause(string cause)
    {
        IOException inner = new("The connection broke off.");

        CliException error = StreamErrors.FirstNumbersMissing(cause, inner);

        Assert.Equal("The live statistics stream ended before the first numbers arrived: " + cause + ".", error.Message);
        Assert.Equal("Run the command again; `kyberware status` checks the server and the workspace.", error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Same(inner, error.InnerException);
    }

    [Fact]
    public void The_causes_of_e7_are_those_of_the_spec()
    {
        Assert.Equal("the server closed it", WatchTexts.ServerClosedIt);
        Assert.Equal("it broke off", WatchTexts.ItBrokeOff);
        Assert.Equal("nothing arrived for 30 seconds", WatchTexts.NothingArrived(TimeSpan.FromSeconds(30)));
    }

    /// <summary>An answer of the stream route.</summary>
    private static KyberwareApiException Answer(int status, string? type, TimeSpan? retryAfter = null, string? errors = null)
    {
        ApiProblem? problem = type is null && errors is null
            ? null
            : new ApiProblem
            {
                Type = type,
                Status = status,
                Errors = errors is null
                    ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                    : new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [errors] = ["The window must start before it ends."] },
            };
        return new KyberwareApiException("GET", WatchTestData.StreamPath, status, problem, retryAfter);
    }
}
