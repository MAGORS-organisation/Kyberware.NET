using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

/// <summary>How <see cref="KyberwareApiClient.GetListAsync{T}"/> reads a list over its pages.</summary>
public sealed class KyberwareApiClientListTests
{
    private const string Path = "/api/v1/things";

    private static readonly Uri Server = new("https://kyberware.test");

    private readonly List<TimeSpan> _delays = [];

    [Fact]
    public async Task A_list_is_read_to_its_end_with_the_filters_on_each_page()
    {
        Dictionary<string, string?> filters = new(StringComparer.Ordinal) { ["status"] = "new", ["search"] = null, ["include_deleted"] = "true" };
        using FakeHttpMessageHandler handler = Script(Page(1, 200, "a+b/c="), Page(201, 200, "next"), Page(401, 1));

        ApiList<Thing> list = await ReadAsync(handler, filters);

        Assert.Equal(Enumerable.Range(1, 401), list.Items.Select(item => item.Id));
        Assert.False(list.HasMore);
        Assert.Equal(
            [
                "?status=new&include_deleted=true&limit=200",
                "?status=new&include_deleted=true&limit=200&cursor=a%2Bb%2Fc%3D",
                "?status=new&include_deleted=true&limit=200&cursor=next",
            ],
            Queries(handler));
        Assert.Equal(3, filters.Count);
    }

    [Fact]
    public async Task An_empty_list_needs_one_request()
    {
        using FakeHttpMessageHandler handler = Script("""{"items":[]}""");

        ApiList<Thing> list = await ReadAsync(handler);

        Assert.Empty(list.Items);
        Assert.False(list.HasMore);
        Assert.Equal(["?limit=200"], Queries(handler));
    }

    [Theory]
    [InlineData("""{"items":[{"id":2}],"next_cursor":""}""", 2)]
    [InlineData("""{"items":[{"id":2}],"next_cursor":null}""", 2)]
    [InlineData("""{"items":[],"next_cursor":"more"}""", 1)]
    public async Task A_page_without_items_or_without_a_cursor_is_the_last_one(string last, int count)
    {
        using FakeHttpMessageHandler handler = Script(Page(1, 1, "next"), last);

        ApiList<Thing> list = await ReadAsync(handler);

        Assert.Equal(count, list.Items.Count);
        Assert.False(list.HasMore);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(200, true, "?limit=200")]
    [InlineData(250, true, "?limit=200", "?limit=50&cursor=200")]
    [InlineData(300, false, "?limit=200", "?limit=100&cursor=200")]
    [InlineData(301, false, "?limit=200", "?limit=101&cursor=200")]
    [InlineData(int.MaxValue, false, "?limit=200", "?limit=200&cursor=200")]
    public async Task No_more_items_are_read_than_the_caller_wants(int most, bool more, params string[] queries)
    {
        using FakeHttpMessageHandler handler = new(request => PageOf(300, request));

        ApiList<Thing> list = await ReadAsync(handler, most: most);

        Assert.Equal(Math.Min(most, 300), list.Items.Count);
        Assert.Equal(more, list.HasMore);
        Assert.Equal(queries, Queries(handler));
    }

    [Fact]
    public async Task A_page_that_is_larger_than_asked_for_is_cut()
    {
        using FakeHttpMessageHandler handler = Script(Page(1, 3));

        ApiList<Thing> list = await ReadAsync(handler, most: 2);

        Assert.Equal([1, 2], list.Items.Select(item => item.Id));
        Assert.True(list.HasMore);
    }

    [Fact]
    public async Task A_caller_that_wants_nothing_is_a_programming_error()
    {
        using FakeHttpMessageHandler handler = Script(Page(1, 1));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ReadAsync(handler, most: 0));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a", "b", "a")]
    [InlineData("a", "b", "b")]
    public async Task A_cursor_that_comes_back_ends_the_reading_with_an_error(params string[] cursors)
    {
        // The last cursor stays, so without the check the list would never end.
        using FakeHttpMessageHandler handler = Script([.. cursors.Select((cursor, index) => Page(index + 1, 1, cursor))]);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ReadAsync(handler));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "The Kyberware server at https://kyberware.test answered GET /api/v1/things with the cursor of an earlier page, so the list has no end.",
            error.Message);
        Assert.Equal("Try again. If it keeps failing, contact the server operator.", error.Hint);
        Assert.Equal(cursors.Length, handler.Requests.Count);
    }

    [Fact]
    public async Task A_caller_that_has_enough_does_not_need_the_end_of_the_list()
    {
        using FakeHttpMessageHandler handler = Script(Page(1, 1, "a"), Page(2, 1, "a"));

        ApiList<Thing> list = await ReadAsync(handler, most: 2);

        Assert.Equal(2, list.Items.Count);
        Assert.True(list.HasMore);
    }

    [Theory]
    [InlineData("""{"items":null}""")]
    [InlineData("""{}""")]
    [InlineData("""[{"id":1}]""")]
    public async Task An_answer_that_is_no_page_cannot_be_read(string answer)
    {
        using FakeHttpMessageHandler handler = Script(answer);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ReadAsync(handler));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "The Kyberware server at https://kyberware.test answered GET /api/v1/things with a response this version of the CLI cannot read.",
            error.Message);
    }

    [Fact]
    public async Task A_failure_of_a_later_page_is_the_failure_of_the_list()
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(_ => ++calls == 1
            ? Json(HttpStatusCode.OK, Page(1, 200, "next"))
            : Json(HttpStatusCode.InternalServerError, """{"type":"https://kyberware.net/problems/internal-error","status":500}"""));

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => ReadAsync(handler));

        Assert.Equal(500, error.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(57)] // What the server asks a fast reader for: it counts the requests of one minute.
    [InlineData(60)]
    public async Task A_rate_limit_after_the_first_page_is_waited_out(int seconds)
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(_ => ++calls switch
        {
            1 => Json(HttpStatusCode.OK, Page(1, 200, "next")),
            2 => RateLimited(seconds),
            _ => Json(HttpStatusCode.OK, Page(201, 1)),
        });

        ApiList<Thing> list = await ReadAsync(handler);

        Assert.Equal(201, list.Items.Count);
        Assert.Equal([TimeSpan.FromSeconds(seconds)], _delays);
        Assert.Equal(["?limit=200", "?limit=200&cursor=next", "?limit=200&cursor=next"], Queries(handler));
    }

    [Fact]
    public async Task A_wait_that_is_longer_than_the_minute_of_the_server_is_an_error()
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(_ => ++calls == 1 ? Json(HttpStatusCode.OK, Page(1, 200, "next")) : RateLimited(61));

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => ReadAsync(handler));

        Assert.Equal(TimeSpan.FromSeconds(61), error.RetryAfter);
        Assert.Empty(_delays);
    }

    [Theory]
    [InlineData(false, 2, false)]
    [InlineData(true, 2, true)]
    [InlineData(true, 30, true)]
    [InlineData(true, 31, false)] // Nothing is read yet, so the user can do something else and start again.
    public async Task A_rate_limit_of_the_first_page_is_waited_out_when_the_caller_says_so(bool retry, int seconds, bool waits)
    {
        int calls = 0;
        using FakeHttpMessageHandler handler = new(_ => ++calls == 1 ? RateLimited(seconds) : Json(HttpStatusCode.OK, Page(1, 1)));

        if (waits)
        {
            Assert.Single((await ReadAsync(handler, retryOnRateLimit: retry)).Items);
        }
        else
        {
            KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => ReadAsync(handler, retryOnRateLimit: retry));
            Assert.Equal(429, error.StatusCode);
        }

        Assert.Equal(waits ? 2 : 1, handler.Requests.Count);
    }

    [Fact]
    public async Task Cancellation_between_two_pages_ends_the_reading_without_a_part_of_the_list()
    {
        using CancellationTokenSource interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using FakeHttpMessageHandler handler = new(_ =>
        {
            interrupt.Cancel();
            return Json(HttpStatusCode.OK, Page(1, 200, "next"));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(handler, cancellationToken: interrupt.Token));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Cancellation_while_a_page_is_on_its_way_ends_the_reading()
    {
        using CancellationTokenSource interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int calls = 0;
        using FakeHttpMessageHandler handler = new(async (_, cancellationToken) =>
        {
            if (++calls == 1)
            {
                return Json(HttpStatusCode.OK, Page(1, 200, "next"));
            }

            await interrupt.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The request was not cancelled.");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(handler, cancellationToken: interrupt.Token));

        Assert.Equal(2, handler.Requests.Count);
    }

    private async Task<ApiList<Thing>> ReadAsync(
        FakeHttpMessageHandler handler,
        IReadOnlyDictionary<string, string?>? query = null,
        int most = int.MaxValue,
        bool retryOnRateLimit = false,
        CancellationToken? cancellationToken = null)
    {
        using HttpClient http = new(handler, disposeHandler: false);
        KyberwareApiClient client = new(
            http,
            Server,
            credential: null,
            delay: (wait, _) =>
            {
                _delays.Add(wait);
                return Task.CompletedTask;
            });
        return await client.GetListAsync<Thing>(Path, query, cancellationToken ?? TestContext.Current.CancellationToken, most, retryOnRateLimit);
    }

    /// <summary>Plays the answers in order; the last one repeats.</summary>
    private static FakeHttpMessageHandler Script(params string[] answers)
    {
        int next = 0;
        return new FakeHttpMessageHandler(_ => Json(HttpStatusCode.OK, answers[Math.Min(next++, answers.Length - 1)]));
    }

    /// <summary>A page of a list of <paramref name="total"/> items whose cursor is the number of the items before the page.</summary>
    private static HttpResponseMessage PageOf(int total, HttpRequestMessage request)
    {
        Dictionary<string, string> query = request.RequestUri!.Query.TrimStart('?')
            .Split('&')
            .Select(pair => pair.Split('='))
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
        int limit = int.Parse(query["limit"], CultureInfo.InvariantCulture);
        int start = int.Parse(query.GetValueOrDefault("cursor", "0"), CultureInfo.InvariantCulture);
        int count = Math.Min(limit, total - start);
        string? cursor = start + count < total ? (start + count).ToString(CultureInfo.InvariantCulture) : null;
        return Json(HttpStatusCode.OK, Page(start + 1, count, cursor));
    }

    private static string Page(int first, int count, string? nextCursor = null)
    {
        string items = string.Join(
            ',',
            Enumerable.Range(first, count).Select(id => string.Create(CultureInfo.InvariantCulture, $$"""{"id":{{id}}}""")));
        return "{\"items\":[" + items + "]" + (nextCursor is null ? string.Empty : ",\"next_cursor\":" + JsonSerializer.Serialize(nextCursor)) + "}";
    }

    private static HttpResponseMessage RateLimited(int seconds)
    {
        HttpResponseMessage response = Json(
            HttpStatusCode.TooManyRequests,
            """{"type":"https://kyberware.net/problems/rate-limited","status":429}""");
        response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        return response;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string[] Queries(FakeHttpMessageHandler handler) =>
        [.. handler.Requests.Select(request => request.Uri.Query)];

    /// <summary>An item of the list.</summary>
    /// <param name="Id">Its number.</param>
    private sealed record Thing(int Id);
}
