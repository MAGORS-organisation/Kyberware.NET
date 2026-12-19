using System.Net;
using System.Text;
using System.Text.Json;

using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class OidcHttpTests
{
    private static readonly Uri Token = new(OidcFixtures.TokenEndpoint + "?secret-query=1");

    [Fact]
    public async Task A_form_is_posted_with_json_accepted_the_user_agent_and_no_authorization()
    {
        List<string> verbose = [];
        using FakeHttpMessageHandler handler = new(_ => OidcFixtures.Json(HttpStatusCode.OK, """{"access_token":"a"}"""));
        using HttpClient http = new(handler);

        OidcFormAnswer answer = await new OidcHttp(http, verbose.Add).PostFormAsync(
            Token,
            [new("grant_type", "refresh_token"), new("refresh_token", "sEcReT value&=")],
            TestContext.Current.CancellationToken);

        Assert.True(answer.IsSuccess);
        CapturedRequest request = handler.SingleRequest;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/x-www-form-urlencoded", request.ContentType);
        Assert.Equal("refresh_token", OidcFixtures.Form(request.Body)["grant_type"]);
        Assert.Equal("sEcReT value&=", OidcFixtures.Form(request.Body)["refresh_token"]);
        Assert.Equal("application/json", request.Headers["Accept"]);
        Assert.Equal("kyberware-cli/" + CliApplication.ProductVersion, request.Headers["User-Agent"]);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        string line = Assert.Single(verbose);
        Assert.StartsWith("POST login.example.com/realms/kyberware/protocol/openid-connect/token → 200 (", line, StringComparison.Ordinal);
        Assert.EndsWith(" ms)", line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_error_answer_with_a_json_error_is_an_answer()
    {
        using FakeHttpMessageHandler handler = new(_ => OidcFixtures.ErrorAnswer("invalid_grant", description: "expired"));
        using HttpClient http = new(handler);

        OidcFormAnswer answer = await new OidcHttp(http, null).PostFormAsync(Token, [], TestContext.Current.CancellationToken);

        Assert.False(answer.IsSuccess);
        Assert.Equal("invalid_grant", answer.Error);
        Assert.Equal("expired", answer.ErrorDescription);
        Assert.DoesNotContain("expired", answer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_401_without_json_counts_as_invalid_client()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using HttpClient http = new(handler);

        OidcFormAnswer answer = await new OidcHttp(http, null).PostFormAsync(Token, [], TestContext.Current.CancellationToken);

        Assert.Equal(OidcFormAnswer.InvalidClient, answer.Error);
    }

    [Fact]
    public async Task A_post_with_another_status_and_no_json_error_is_exit_1()
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") });
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, null).PostFormAsync(Token, [], TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "The identity provider at login.example.com answered POST /realms/kyberware/protocol/openid-connect/token with HTTP 502.",
            error.Message);
        Assert.Equal(OidcHttp.LaterHint, error.Hint);
    }

    [Fact]
    public async Task A_redirect_is_never_followed()
    {
        using FakeHttpMessageHandler handler = new(_ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example.com/");
            return response;
        });
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, null).GetJsonAsync(new Uri(OidcFixtures.Authority + OidcConstants.DiscoverySuffix), TestContext.Current.CancellationToken));

        Assert.Equal(
            "The identity provider at login.example.com answered GET /realms/kyberware/.well-known/openid-configuration with a redirect"
                + " (HTTP 302), which the CLI does not follow.",
            error.Message);
        Assert.Equal(
            "Ask the server operator to check the identity provider's address (Kyberware:Identity:Oidc:Authority).",
            error.Hint);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_get_with_an_error_status_is_exit_1()
    {
        using FakeHttpMessageHandler handler = new(_ => OidcFixtures.ErrorAnswer("not_found", HttpStatusCode.NotFound));
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, null).GetJsonAsync(new Uri("https://login.example.com/x?y=1"), TestContext.Current.CancellationToken));

        Assert.Equal("The identity provider at login.example.com answered GET /x with HTTP 404.", error.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public async Task A_success_that_is_not_a_json_object_is_exit_1(string body)
    {
        using FakeHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, null).GetJsonAsync(new Uri(OidcFixtures.Authority), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("The identity provider at login.example.com sent an answer that is not valid JSON.", error.Message);
    }

    [Fact]
    public async Task A_document_of_1_MiB_is_read_and_one_byte_more_is_refused()
    {
        string padding = new(' ', OidcConstants.MaxDocumentBytes - 2);
        using FakeHttpMessageHandler fits = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{" + padding + "}") });
        using HttpClient fitting = new(fits);
        using FakeHttpMessageHandler over = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{" + padding + " }") });
        using HttpClient tooLarge = new(over);

        JsonElement document = await new OidcHttp(fitting, null).GetJsonAsync(new Uri(OidcFixtures.Authority), TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(tooLarge, null).GetJsonAsync(new Uri(OidcFixtures.Authority), TestContext.Current.CancellationToken));

        Assert.Equal(JsonValueKind.Object, document.ValueKind);
        Assert.Contains("not valid JSON", error.Message, StringComparison.Ordinal);
        Assert.Equal(OidcConstants.MaxDocumentBytes + 1, Encoding.UTF8.GetByteCount("{" + padding + " }"));
    }

    [Fact]
    public async Task No_answer_names_the_host_and_the_reason()
    {
        List<string> verbose = [];
        using FakeHttpMessageHandler handler = new(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known."));
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, verbose.Add).GetJsonAsync(new Uri(OidcFixtures.Authority), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.StartsWith("Cannot reach the identity provider at login.example.com: ", error.Message, StringComparison.Ordinal);
        Assert.Equal(OidcHttp.NetworkHint, error.Hint);
        Assert.Single(verbose);
    }

    [Fact]
    public async Task A_timeout_is_named_as_such()
    {
        using FakeHttpMessageHandler handler = new((_, _) => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));
        using HttpClient http = new(handler);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => new OidcHttp(http, null).GetJsonAsync(new Uri(OidcFixtures.Authority), TestContext.Current.CancellationToken));

        Assert.Equal("Cannot reach the identity provider at login.example.com: the request timed out.", error.Message);
    }

    [Fact]
    public async Task A_revocation_reports_why_it_failed()
    {
        using FakeHttpMessageHandler error = new(_ => OidcFixtures.ErrorAnswer("unsupported_token_type"));
        using HttpClient withError = new(error);
        using FakeHttpMessageHandler status = new(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using HttpClient withStatus = new(status);
        using FakeHttpMessageHandler done = new(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using HttpClient withDone = new(done);

        Assert.Equal("unsupported_token_type", await new OidcHttp(withError, null).TryPostFormAsync(Token, [], TestContext.Current.CancellationToken));
        Assert.Equal("HTTP 503", await new OidcHttp(withStatus, null).TryPostFormAsync(Token, [], TestContext.Current.CancellationToken));
        Assert.Null(await new OidcHttp(withDone, null).TryPostFormAsync(Token, [], TestContext.Current.CancellationToken));
    }
}
