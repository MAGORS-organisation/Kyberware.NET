using System.Net;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Apps;

public sealed class SdkKeyOperationsTests
{
    private const string MaybeCreatedHint =
        "A key may have been created without its secret reaching you; `kyberware apps sdk-keys list com.example.shop` shows it, and"
        + " `kyberware apps sdk-keys revoke com.example.shop <prefix>` removes it.";

    private static readonly string KeysPath = WorkspaceFixtures.SdkKeysPath();

    [Fact]
    public async Task Create_posts_without_a_body_with_a_fresh_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, KeysPath, HttpStatusCode.Created, WorkspaceFixtures.SdkKeyCreatedObject().ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        SdkKeyCreatedResponse created = await SdkKeyOperations.CreateAsync(
            api,
            IosApp(),
            "com.example.shop",
            TestContext.Current.CancellationToken);

        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, KeysPath));
        Assert.Null(post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.Equal(WorkspaceFixtures.SdkSecret, created.Secret);
        Assert.Equal(WorkspaceFixtures.SdkPrefix, created.Prefix);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_gets_the_change_apps_message()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, KeysPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.",
            error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task A_lost_secret_names_the_prefix_and_the_revoke_command()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Post,
            KeysPath,
            _ => WorkspaceFixtures.LostSecretResponse(WorkspaceFixtures.SdkKeyId, WorkspaceFixtures.SdkPrefix));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(
            "The SDK key was created, but the answer that carried its secret was lost on the way, and the server shows a secret only"
                + " once. Its prefix is SdKy1234.",
            error.Message);
        Assert.Equal("Revoke it with `kyberware apps sdk-keys revoke com.example.shop SdKy1234` and create a new one.", error.Hint);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, KeysPath));
    }

    [Theory]
    [InlineData(WorkspaceFixtures.SdkKeyId, null, WorkspaceFixtures.SdkKeyId)]
    [InlineData(WorkspaceFixtures.SdkKeyId, "a;rm -rf", WorkspaceFixtures.SdkKeyId)]
    [InlineData("not-an-id", null, "<prefix>")]
    [InlineData(null, null, "<prefix>")]
    public async Task A_lost_secret_without_a_usable_prefix_names_the_id_or_a_placeholder(
        string? issuedId,
        string? issuedPrefix,
        string expected)
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, KeysPath, _ => WorkspaceFixtures.LostSecretResponse(issuedId, issuedPrefix));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "ios:com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal("Revoke it with `kyberware apps sdk-keys revoke ios:com.example.shop " + expected + "` and create a new one.", error.Hint);
    }

    [Fact]
    public async Task No_answer_after_the_retries_may_have_created_a_key()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, KeysPath, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.StartsWith("Cannot reach the Kyberware server at ", error.Message, StringComparison.Ordinal);
        Assert.Equal(MaybeCreatedHint, error.Hint);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Post, KeysPath).Count);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, KeysPath).Select(request => request.Headers["Idempotency-Key"]).Distinct());
    }

    [Fact]
    public async Task An_unreadable_answer_may_have_created_a_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, KeysPath, HttpStatusCode.Created, "{\"id\":");
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.Equal(MaybeCreatedHint, error.Hint);
    }

    [Fact]
    public async Task A_cancelled_request_may_have_created_a_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, KeysPath, HttpStatusCode.Created, WorkspaceFixtures.SdkKeyCreatedObject().ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", cancelled.Token));

        Assert.Equal(ExitCodes.Cancelled, error.ExitCode);
        Assert.Equal("The command was cancelled.", error.Message);
        Assert.Equal(MaybeCreatedHint, error.Hint);
    }

    [Fact]
    public async Task A_redirect_created_nothing_and_is_reported_as_it_is()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, KeysPath, _ => Redirect());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => SdkKeyOperations.CreateAsync(api, IosApp(), "com.example.shop", TestContext.Current.CancellationToken));

        Assert.True(error.IsRedirect);
        Assert.NotEqual(MaybeCreatedHint, error.Hint);
    }

    [Fact]
    public void Write_shows_the_secret_once_with_the_copy_warning_and_the_note()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        SdkKeyOperations.Write(capture.Writer, Created(), IosApp());

        Assert.Equal(
            [
                "✓ SDK key created for iOS · com.example.shop.",
                "  Key  " + WorkspaceFixtures.SdkSecret,
                "· Put it in the Kyberware SDK configuration of the app. It can only call the SDK endpoints (install and link resolution,"
                    + " events, login hints); it cannot read or change the workspace, so it may ship inside the app.",
            ],
            capture.StdoutLines);
        Assert.Equal(["! Copy the key now: Kyberware shows it only this once and keeps only a hash of it."], capture.StderrLines);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public void Write_leaves_the_secret_to_the_document_in_the_machine_formats(string format)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(format, ignoreCase: true));

        SdkKeyOperations.Write(capture.Writer, Created(), IosApp());

        Assert.Empty(capture.Stdout);
        Assert.DoesNotContain(WorkspaceFixtures.SdkSecretPart, capture.Stderr, StringComparison.Ordinal);
        Assert.Equal("✓ SDK key created for iOS · com.example.shop.", capture.StderrLines[0]);
    }

    private static AppResponse IosApp() => WorkspaceFixtures.Read<AppResponse>(WorkspaceFixtures.IosAppObject());

    private static SdkKeyCreatedResponse Created() =>
        WorkspaceFixtures.Read<SdkKeyCreatedResponse>(WorkspaceFixtures.SdkKeyCreatedObject());

    private static HttpResponseMessage Redirect()
    {
        HttpResponseMessage response = new(HttpStatusCode.Found);
        response.Headers.Location = new Uri("https://elsewhere.example.test/api/v1/apps");
        return response;
    }
}
