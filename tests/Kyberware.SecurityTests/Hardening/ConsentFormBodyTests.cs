using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.SecurityTests.Hardening;

/// <summary>
/// The consent form is the only body that an edge node reads, and everybody can send one. The node reads at most 8,192
/// bytes of it, whatever the request says about its length, and it reads only the type that its own page sends.
/// </summary>
/// <remarks>The tests use the real server, because the test server does not know a body in chunks.</remarks>
public sealed partial class ConsentFormBodyTests : IDisposable
{
    private const string Slug = "consent-body";
    private const string FormType = "application/x-www-form-urlencoded";
    private const string InAppBrowser =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Mobile Safari/537.36 Instagram 330.0.0.0.1";

    private readonly EdgeApiFactory _factory = new();
    private readonly HttpClient _client = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <inheritdoc />
    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFormOfTheInterstitial_IsAccepted_WithAndWithoutALength(bool isChunked)
    {
        string token = await StartAsync();

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(FormType, Form(token), isChunked)).Status);
    }

    [Theory]
    [InlineData(8_192, HttpStatusCode.OK)]
    [InlineData(8_193, HttpStatusCode.NotFound)]
    [InlineData(2_000_000, HttpStatusCode.NotFound)]
    public async Task TheLimitCountsTheBytesThatArrive(int length, HttpStatusCode expected)
    {
        string token = await StartAsync();

        Assert.Equal(expected, (await SendAsync(FormType, FormWith(token), isChunked: true)).Status);
        Assert.Equal(expected, (await SendAsync(FormType, FormWith(await TokenAsync()))).Status);

        // At the limit, each field is short enough, so only the size of the form decides.
        string FormWith(string token) => $"{Form(token)}&first={new string('v', 4_000)}&second=".PadRight(length, 'v');
    }

    [Fact]
    public async Task EachUnusableBody_GetsTheAnswerOfAnUnusableForm()
    {
        string token = await StartAsync();
        (HttpStatusCode Status, string Page) unusable = await SendAsync(FormType, "token=unusable");

        Assert.Equal(HttpStatusCode.NotFound, unusable.Status);

        foreach ((string? type, string body) in new[]
        {
            ("multipart/form-data; boundary=x", $"--x\r\nContent-Disposition: form-data; name=\"token\"\r\n\r\n{token}\r\n--x--\r\n"),
            ("text/plain", Form(token)),
            (null, Form(token)),
            (FormType, string.Concat(Enumerable.Range(0, 20).Select(static i => $"field{i}=&")) + Form(token)),
            (FormType, new string('n', 100) + "=&" + Form(token)),
            (FormType, "other=" + new string('v', 5_000) + "&" + Form(token)),
        })
        {
            Assert.Equal(unusable, await SendAsync(type, body));
            Assert.Equal(unusable, await SendAsync(type, body, isChunked: true));
        }

        // None of them used the token up.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(FormType, Form(token))).Status);
    }

    /// <summary>A client can send one byte now and then, so that the connection never looks idle.</summary>
    [Fact]
    public async Task AFormThatArrivesTooSlowly_GetsTheAnswerOfAnUnusableForm()
    {
        string token = await StartAsync();

        // Somebody who hangs up in the middle of a form takes nothing from the others.
        (await OpenAsync()).Dispose();

        using TcpClient slow = await OpenAsync();
        NetworkStream connection = slow.GetStream();
        byte[] answer = new byte[64];
        Task<int> read = connection.ReadAtLeastAsync(answer, 12, throwOnEndOfStream: false, Ct).AsTask();

        for (int i = 0; i < 60 && !read.IsCompleted; i++)
        {
            await connection.WriteAsync("1\r\nv\r\n"u8.ToArray(), Ct);
            _ = await Task.WhenAny(read, Task.Delay(TimeSpan.FromMilliseconds(500), Ct));
        }

        Assert.True(read.IsCompleted, "The edge node still waits for the form.");
        Assert.StartsWith("HTTP/1.1 404", Encoding.ASCII.GetString(answer, 0, await read), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(FormType, Form(token))).Status);

        async Task<TcpClient> OpenAsync()
        {
            TcpClient client = new();
            await client.ConnectAsync(IPAddress.Loopback, _factory.ClientOptions.BaseAddress.Port, Ct);
            await client.GetStream().WriteAsync(
                Encoding.ASCII.GetBytes(
                    $"POST /_dl/consent HTTP/1.1\r\nHost: {FakeDomainConfigStore.KnownHost}\r\nContent-Type: {FormType}\r\n" +
                    $"{EdgeApiFactory.ClientAddressHeader}: 198.51.100.24\r\nTransfer-Encoding: chunked\r\n\r\n6\r\ntoken=\r\n"),
                Ct);

            return client;
        }
    }

    [Fact]
    public async Task NoOtherRoute_TakesABody()
    {
        _ = await StartAsync();

        IEnumerable<string> routes =
            from endpoint in _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            let methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
            where methods is null || methods.Any(static method => method is not ("GET" or "HEAD"))
            orderby endpoint.RoutePattern.RawText
            select string.Join(' ', methods ?? ["any"]) + " " + endpoint.RoutePattern.RawText;

        // The health checks answer each method and never look at the request.
        Assert.Equal(["POST /_dl/consent", "any /healthz", "any /readyz"], routes);
    }

    private static string Form(string token) => "token=" + Uri.EscapeDataString(token);

    private async Task<string> StartAsync()
    {
        _factory.UseKestrel(0);
        _factory.Links.Add(
            FakeDomainConfigStore.KnownHost,
            FakeLinkStore.InterstitialLink(Slug, "https://www.example.com/promo", "https://play.google.com/store/apps/details?id=com.example.app") with
            {
                TenantConsentMode = ConsentMode.Full,
            });
        _factory.StartServer();

        return await TokenAsync();
    }

    private async Task<string> TokenAsync()
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, "/" + Slug);
        using HttpResponseMessage response = await _client.SendAsync(request, Ct);
        Match field = TokenField().Match(await response.Content.ReadAsStringAsync(Ct));
        Assert.True(field.Success, "The page has no consent form.");

        return WebUtility.HtmlDecode(field.Groups[1].Value);
    }

    private async Task<(HttpStatusCode Status, string Page)> SendAsync(string? type, string body, bool isChunked = false)
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, "/_dl/consent");
        request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(body));
        request.Content.Headers.ContentType = type is null ? null : MediaTypeHeaderValue.Parse(type);
        request.Headers.TransferEncodingChunked = isChunked;
        using HttpResponseMessage response = await _client.SendAsync(request, Ct);

        return (response.StatusCode, Nonce().Replace(await response.Content.ReadAsStringAsync(Ct), "nonce"));
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        HttpRequestMessage request = new(method, new Uri(_factory.ClientOptions.BaseAddress, path));
        request.Headers.Host = FakeDomainConfigStore.KnownHost;
        request.Headers.Add(EdgeApiFactory.ClientAddressHeader, "198.51.100.23");
        request.Headers.TryAddWithoutValidation("User-Agent", InAppBrowser);

        return request;
    }

    [GeneratedRegex("name=\"token\" value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex TokenField();

    [GeneratedRegex("nonce=\"[A-Za-z0-9_-]{22}\"", RegexOptions.CultureInvariant)]
    private static partial Regex Nonce();
}
