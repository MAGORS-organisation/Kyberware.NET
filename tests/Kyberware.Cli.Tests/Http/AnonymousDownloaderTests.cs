using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Http;

public sealed class AnonymousDownloaderTests
{
    private static readonly Uri QrUrl = new("https://go.example.com/autumn/qr?format=png&size=512");

    [Fact]
    public async Task Fetches_without_any_credential_with_the_user_agent_and_accept()
    {
        using FakeHttpMessageHandler handler = new(_ => Image("image/png", [0x89, 0x50, 0x4E, 0x47]));
        using HttpClient http = new(handler);
        List<string> log = [];
        AnonymousDownloader downloader = new(http, log.Add);

        DownloadResult result = await downloader.GetAsync(QrUrl, null, "image/png", 1024, TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("image/png", result.MediaType);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, result.Body);
        Assert.Null(result.Problem);
        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(QrUrl.AbsoluteUri, request.Uri.AbsoluteUri);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        Assert.False(request.Headers.ContainsKey("X-Api-Key"));
        Assert.Equal("kyberware-cli/" + CliApplication.ProductVersion, request.Headers["User-Agent"]);
        Assert.Equal("image/png", request.Headers["Accept"]);
        Assert.StartsWith("GET /autumn/qr?format=png&size=512 → 200 (", Assert.Single(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sends_no_credential_even_when_the_signed_in_profile_has_a_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, "/autumn/qr", _ => Image("image/svg+xml", Encoding.UTF8.GetBytes("<svg/>")));
        CliContext context = cli.CreateContext();
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        Assert.NotNull(profile.Credential);

        AnonymousDownloader downloader = new(context.HttpClients());
        DownloadResult result = await downloader.GetAsync(
            new Uri("https://go.example.com/autumn/qr"), null, "image/svg+xml", 1024, TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.False(cli.AnyRequestCarried(CliHarness.ApiKey));
        Assert.False(cli.Requests.Single().Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Sends_the_host_header_it_is_given()
    {
        HttpRequestMessage? seen = null;
        string? host = null;
        using FakeHttpMessageHandler handler = new(request =>
        {
            seen = request;
            host = request.Headers.Host;
            return Image("image/svg+xml", Encoding.UTF8.GetBytes("<svg/>"));
        });
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        await downloader.GetAsync(
            new Uri("http://localhost:8081/autumn/qr?format=svg"), "go.example.com", "image/svg+xml", 1024, TestContext.Current.CancellationToken);

        Assert.NotNull(seen);
        Assert.Equal("go.example.com", host);
        Assert.Equal("http://localhost:8081/autumn/qr?format=svg", handler.SingleRequest.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_refused_and_named_in_mebibytes()
    {
        using FakeHttpMessageHandler handler = new(_ => Image("image/png", new byte[(10 * 1024 * 1024) + 1]));
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => downloader.GetAsync(QrUrl, null, "image/png", 10 * 1024 * 1024, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The answer from go.example.com is larger than 10 MiB.", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task A_streamed_body_over_the_limit_is_refused()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BreakingStream(new byte[3 * 1024 * 1024], breakAtEnd: false)),
        });
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => downloader.GetAsync(QrUrl, null, "image/png", 2 * 1024 * 1024, TestContext.Current.CancellationToken));

        Assert.Equal("The answer from go.example.com is larger than 2 MiB.", error.Message);
    }

    [Fact]
    public async Task A_redirect_is_returned_and_not_followed()
    {
        using FakeHttpMessageHandler handler = new(_ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example.net/qr");
            return response;
        });
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        DownloadResult result = await downloader.GetAsync(QrUrl, null, "image/png", 1024, TestContext.Current.CancellationToken);

        Assert.Equal(302, result.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task An_error_answer_carries_its_problem_and_retry_after()
    {
        using FakeHttpMessageHandler handler = new(_ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent(
                    """{"type":"https://kyberware.net/problems/rate-limited","status":429,"detail":"Slow down."}""",
                    Encoding.UTF8,
                    "application/problem+json"),
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
            return response;
        });
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        DownloadResult result = await downloader.GetAsync(QrUrl, null, "image/png", 1024, TestContext.Current.CancellationToken);

        Assert.Equal(429, result.StatusCode);
        Assert.Equal("Slow down.", result.Problem?.Detail);
        Assert.Equal(TimeSpan.FromSeconds(20), result.RetryAfter);
    }

    [Fact]
    public async Task No_answer_names_the_host_and_the_reason_and_keeps_the_cause()
    {
        using FakeHttpMessageHandler handler = new((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException(
                HttpRequestError.ConnectionError,
                "Connection refused",
                new SocketException((int)SocketError.ConnectionRefused))));
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => downloader.GetAsync(new Uri("http://localhost:8081/autumn/qr"), "go.example.com", "image/png", 1024, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Cannot reach localhost:8081: the connection was refused.", error.Message);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Theory]
    [InlineData("ftp://go.example.com/autumn/qr")]
    [InlineData("https://user:secret@go.example.com/autumn/qr")]
    public async Task Only_http_addresses_without_user_information_are_fetched(string address)
    {
        using FakeHttpMessageHandler handler = new(_ => Image("image/png", [1]));
        using HttpClient http = new(handler);
        AnonymousDownloader downloader = new(http);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => downloader.GetAsync(new Uri(address), null, "image/png", 1024, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    private static HttpResponseMessage Image(string mediaType, byte[] bytes)
    {
        ByteArrayContent content = new(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
