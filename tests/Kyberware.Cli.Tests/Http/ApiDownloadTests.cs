using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Cli.Http;

namespace Kyberware.Cli.Tests.Http;

public sealed class ApiDownloadTests
{
    private const string Credential = "kyberware_Ab12Cd34_S3cretS3cretS3cretS3cretS3cretS3cretS3cretAb";

    private const string ExportPath = "/api/v1/analytics/export";

    private static readonly Uri Server = new("https://kyberware.test");

    private static readonly byte[] Body = Encoding.UTF8.GetBytes("key,clicks\r\nSK,12\r\n");

    [Fact]
    public async Task A_get_sends_the_accept_header_and_the_escaped_query_and_leaves_the_body_to_read()
    {
        DateTimeOffset serverDate = new(2026, 12, 5, 17, 42, 13, TimeSpan.Zero);
        using FakeHttpMessageHandler handler = new(_ =>
        {
            HttpResponseMessage response = Answer("text/csv; charset=utf-8");
            response.Headers.Date = serverDate;
            return response;
        });
        using HttpClient http = new(handler);
        KyberwareApiClient api = new(http, Server, Credential);
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["from"] = "2026-11-05T17:42:13Z",
            ["report"] = "breakdown",
            ["link_id"] = null,
            ["dimension"] = "country code",
        };

        await using ApiDownload download = await ApiDownload.GetAsync(
            api,
            ExportPath,
            query,
            "text/csv, application/problem+json",
            TestContext.Current.CancellationToken);

        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://kyberware.test/api/v1/analytics/export?from=2026-11-05T17%3A42%3A13Z&report=breakdown&dimension=country%20code",
            request.Uri.AbsoluteUri);
        Assert.Equal("text/csv, application/problem+json", request.Headers["Accept"]);
        Assert.Equal("Bearer " + Credential, request.Headers["Authorization"]);
        Assert.Equal("text/csv", download.MediaType);
        Assert.Equal((long)Body.Length, download.Length);
        Assert.Equal(serverDate, download.ServerDate);
        Assert.Null(download.SuggestedName);
        Assert.Null(download.FileName(".csv"));

        using MemoryStream copy = new();
        await download.Body.CopyToAsync(copy, TestContext.Current.CancellationToken);
        Assert.Equal(Body, copy.ToArray());
    }

    [Fact]
    public async Task An_answer_without_a_date_has_no_server_date()
    {
        await using ApiDownload download = await DownloadAsync(() => Answer("text/csv"));

        Assert.Null(download.ServerDate);
    }

    [Fact]
    public async Task The_suggested_name_is_the_extended_file_name_first()
    {
        await using ApiDownload download = await DownloadAsync(() =>
        {
            HttpResponseMessage response = Answer("application/zip");
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "fallback.zip",
                FileNameStar = "kyberware-export-acme-20261205.zip",
            };
            return response;
        });

        Assert.Equal("kyberware-export-acme-20261205.zip", download.SuggestedName);
        Assert.Equal("kyberware-export-acme-20261205.zip", download.FileName(".zip"));
        Assert.Equal("kyberware-export-acme-20261205.zip", download.FileName(".ZIP"));
        Assert.Null(download.FileName(".csv"));
    }

    [Theory]
    [InlineData("attachment; filename=report.csv")]
    [InlineData("attachment; filename=\"report.csv\"")]
    public async Task Without_an_extended_name_the_plain_file_name_is_suggested_without_quotes(string header)
    {
        await using ApiDownload download = await DownloadAsync(() =>
        {
            HttpResponseMessage response = Answer("text/csv");
            Assert.True(response.Content.Headers.TryAddWithoutValidation("Content-Disposition", header));
            return response;
        });

        Assert.Equal("report.csv", download.SuggestedName);
        Assert.Equal("report.csv", download.FileName(".csv"));
    }

    [Theory]
    [InlineData("git.cmd")]
    [InlineData("export.zip.cmd")]
    [InlineData("../export.zip")]
    [InlineData(".export.zip")]
    [InlineData("con.zip")]
    public async Task A_suggested_name_that_is_not_safe_is_never_used(string name)
    {
        await using ApiDownload download = await DownloadAsync(() =>
        {
            HttpResponseMessage response = Answer("application/zip");
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name };
            return response;
        });

        Assert.Equal(name, download.SuggestedName);
        Assert.Null(download.FileName(".zip"));
    }

    [Fact]
    public async Task An_error_answer_is_an_api_exception()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(
                """{"type":"https://tools.ietf.org/html/rfc9110","title":"Forbidden","status":403}""",
                Encoding.UTF8,
                "application/problem+json"),
        });
        using HttpClient http = new(handler);
        KyberwareApiClient api = new(http, Server, Credential);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => ApiDownload.GetAsync(api, ExportPath, null, "text/csv", TestContext.Current.CancellationToken));

        Assert.Equal(403, error.StatusCode);
        Assert.Equal(ExportPath, error.Path);
    }

    [Fact]
    public async Task Disposing_the_download_closes_the_body()
    {
        using ScriptedBodyStream body = new(Body);

        ApiDownload download = await DownloadAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        Assert.False(body.IsDisposed);
        await download.DisposeAsync();

        Assert.True(body.IsDisposed);
    }

    private static HttpResponseMessage Answer(string mediaType)
    {
        ByteArrayContent content = new(Body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task<ApiDownload> DownloadAsync(Func<HttpResponseMessage> respond)
    {
        using FakeHttpMessageHandler handler = new(_ => respond());
        using HttpClient http = new(handler);
        KyberwareApiClient api = new(http, Server, Credential);
        return await ApiDownload.GetAsync(api, ExportPath, null, "*/*", TestContext.Current.CancellationToken);
    }
}
