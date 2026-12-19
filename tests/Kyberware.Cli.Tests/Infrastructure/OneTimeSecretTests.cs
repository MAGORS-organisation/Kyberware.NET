using System.Net;
using System.Text.Json;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Links;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class OneTimeSecretTests
{
    /// <summary>A new SDK key secret of the right shape.</summary>
    private const string Secret = "kybsdk_SdKy1234_" + "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";

    [Fact]
    public void A_table_shows_the_secret_on_one_line_then_the_copy_warning()
    {
        using OutputCapture capture = new(OutputFormat.Table);

        OneTimeSecret.Write(capture.Writer, Secret);

        Assert.Equal(new[] { "  Key  " + Secret }, capture.StdoutLines);
        Assert.Equal(
            new[] { "! Copy the key now: Kyberware shows it only this once and keeps only a hash of it." },
            capture.StderrLines);
        Assert.Equal("Copy the key now: Kyberware shows it only this once and keeps only a hash of it.", OneTimeSecret.CopyWarning);
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void The_machine_formats_leave_the_secret_to_their_document(string format)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(format));

        OneTimeSecret.Write(capture.Writer, Secret);

        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void Only_a_conflict_with_the_reason_one_time_secret_means_the_secret_is_lost()
    {
        Assert.True(OneTimeSecret.IsLost(Conflict("one_time_secret", "NeWk1234", null)));
        Assert.False(OneTimeSecret.IsLost(Conflict("in_progress", null, null)));
        Assert.False(OneTimeSecret.IsLost(Conflict("different_request", null, null)));
        Assert.False(OneTimeSecret.IsLost(Conflict(null, null, null)));
        Assert.False(OneTimeSecret.IsLost(new KyberwareApiException(
            "POST",
            "/api/v1/api-keys",
            409,
            new ApiProblem { Type = ProblemCodes.WriteConflict, Status = 409, Extensions = Extensions(("reason", "one_time_secret")) },
            null)));
        Assert.False(OneTimeSecret.IsLost(new KyberwareApiException(
            "POST",
            "/api/v1/api-keys",
            400,
            new ApiProblem { Type = ProblemCodes.IdempotencyConflict, Status = 400, Extensions = Extensions(("reason", "one_time_secret")) },
            null)));
        Assert.False(OneTimeSecret.IsLost(new KyberwareApiException("POST", "/api/v1/api-keys", 409, null, null)));
    }

    [Fact]
    public void A_lost_secret_names_the_prefix_and_how_to_revoke_the_key()
    {
        KyberwareApiException conflict = Conflict("one_time_secret", "NeWk1234", "0193a7c2-0000-7000-8000-0000000000aa");

        CliException ex = OneTimeSecret.Lost(conflict, "The API key", "kyberware keys revoke NeWk1234");

        Assert.Equal(
            "The API key was created, but the answer that carried its secret was lost on the way, and the server shows a secret only once. "
                + "Its prefix is NeWk1234.",
            ex.Message);
        Assert.Equal("Revoke it with `kyberware keys revoke NeWk1234` and create a new one.", ex.Hint);
        Assert.Equal(ExitCodes.ServerError, ex.ExitCode);
        Assert.Same(conflict, ex.InnerException);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("$(id)abc")]
    [InlineData("NeWk12345")]
    [InlineData("NeWk 123")]
    public void A_lost_secret_without_a_usable_prefix_leaves_the_prefix_sentence_out(string? prefix)
    {
        KyberwareApiException conflict = Conflict("one_time_secret", prefix, "0193a7c2-0000-7000-8000-0000000000aa");

        CliException ex = OneTimeSecret.Lost(conflict, "The SDK key", "kyberware apps sdk-keys revoke com.example.shop 0193a7c2-0000-7000-8000-0000000000aa");

        Assert.Equal(
            "The SDK key was created, but the answer that carried its secret was lost on the way, and the server shows a secret only once.",
            ex.Message);
        Assert.Equal(
            "Revoke it with `kyberware apps sdk-keys revoke com.example.shop 0193a7c2-0000-7000-8000-0000000000aa` and create a new one.",
            ex.Hint);
        Assert.Null(OneTimeSecret.IssuedPrefix(conflict));
    }

    [Fact]
    public void The_issued_key_is_named_by_its_prefix_else_by_its_id()
    {
        Assert.Equal("NeWk1234", OneTimeSecret.IssuedReference(Conflict("one_time_secret", "NeWk1234", "0193a7c2-0000-7000-8000-0000000000aa")));
        Assert.Equal(
            "0193a7c2-0000-7000-8000-0000000000aa",
            OneTimeSecret.IssuedReference(Conflict("one_time_secret", null, "{0193A7C2-0000-7000-8000-0000000000AA}")));
        Assert.Null(OneTimeSecret.IssuedReference(Conflict("one_time_secret", null, "not-an-id; rm -rf ~")));
        Assert.Null(OneTimeSecret.IssuedReference(Conflict("one_time_secret", null, null)));
    }

    [Fact]
    public async Task No_answer_after_the_retries_keeps_the_network_message_and_adds_the_hint()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, "/api/v1/api-keys", _ => throw new HttpRequestException("Connection refused."));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException failure = await Assert.ThrowsAsync<CliException>(
            () => api.SendAsync<CreateApiKeyRequest, ApiKeyCreatedResponse>(
                HttpMethod.Post,
                "/api/v1/api-keys",
                new CreateApiKeyRequest { Name = "laptop", Role = "owner" },
                "key-1",
                TestContext.Current.CancellationToken));

        CliException ex = OneTimeSecret.MaybeCreated(failure, "kyberware keys list", "kyberware keys revoke <prefix>");

        Assert.Equal(failure.Message, ex.Message);
        Assert.Equal(ExitCodes.ServerError, ex.ExitCode);
        Assert.Equal(
            "A key may have been created without its secret reaching you; `kyberware keys list` shows it, and "
                + "`kyberware keys revoke <prefix>` removes it.",
            ex.Hint);
        Assert.Same(failure, ex.InnerException);
    }

    [Fact]
    public async Task An_unreadable_answer_keeps_its_message_and_adds_the_hint()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, "/api/v1/apps/0193a7c2-0000-7000-8000-000000000001/sdk-keys", HttpStatusCode.Created, "{\"id\":");
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        CliException failure = await Assert.ThrowsAsync<CliException>(
            () => api.SendAsync<SdkKeyCreatedResponse>(
                HttpMethod.Post,
                "/api/v1/apps/0193a7c2-0000-7000-8000-000000000001/sdk-keys",
                "key-1",
                TestContext.Current.CancellationToken));

        CliException ex = OneTimeSecret.MaybeCreated(
            failure,
            "kyberware apps sdk-keys list com.example.shop",
            "kyberware apps sdk-keys revoke com.example.shop <prefix>");

        Assert.Equal(failure.Message, ex.Message);
        Assert.Equal(ExitCodes.ServerError, ex.ExitCode);
        Assert.Equal(
            "A key may have been created without its secret reaching you; `kyberware apps sdk-keys list com.example.shop` shows it, "
                + "and `kyberware apps sdk-keys revoke com.example.shop <prefix>` removes it.",
            ex.Hint);
        Assert.DoesNotContain(Secret, ex.Message + ex.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cancellation_while_the_request_was_under_way_exits_with_130_and_the_hint()
    {
        OperationCanceledException cancelled = new();

        CliException ex = OneTimeSecret.MaybeCreated(cancelled, "kyberware keys list", "kyberware keys revoke <prefix>");

        Assert.Equal("The command was cancelled.", ex.Message);
        Assert.Equal(ExitCodes.Cancelled, ex.ExitCode);
        Assert.Equal(
            "A key may have been created without its secret reaching you; `kyberware keys list` shows it, and "
                + "`kyberware keys revoke <prefix>` removes it.",
            ex.Hint);
        Assert.Same(cancelled, ex.InnerException);
    }

    [Fact]
    public void A_redirect_never_reached_the_server_and_is_kept_as_it_is()
    {
        CliException redirect = new("The server redirected the request.", ExitCodes.ServerError, "Check the address.") { IsRedirect = true };

        Assert.Same(redirect, OneTimeSecret.MaybeCreated(redirect, "kyberware keys list", "kyberware keys revoke <prefix>"));
    }

    [Fact]
    public void An_http_error_answer_created_nothing_and_keeps_its_translation()
    {
        KyberwareApiException answered = new(
            "POST",
            "/api/v1/api-keys",
            400,
            new ApiProblem { Type = ProblemCodes.ValidationFailed, Status = 400 },
            null);

        CliException ex = OneTimeSecret.MaybeCreated(answered, "kyberware keys list", "kyberware keys revoke <prefix>");

        Assert.Equal(ProblemTranslator.Translate(answered).Message, ex.Message);
        Assert.Equal(ExitCodes.InvalidData, ex.ExitCode);
        Assert.DoesNotContain("may have been created", ex.Hint ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signing_secret_is_shown_with_its_own_label_and_warning()
    {
        const string SigningSecret = "whsec_" + "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789abcdefg";
        using OutputCapture capture = new(OutputFormat.Table);

        OneTimeSecret.Write(capture.Writer, SigningSecret, OneTimeSecret.SigningSecretLabel, OneTimeSecret.SigningSecretWarning);

        Assert.Equal(new[] { "  Signing secret  " + SigningSecret }, capture.StdoutLines);
        Assert.Equal(new[] { "! Copy the signing secret now: Kyberware shows it only this once." }, capture.StderrLines);
        Assert.Equal("Signing secret", OneTimeSecret.SigningSecretLabel);
        Assert.Equal("Copy the signing secret now: Kyberware shows it only this once.", OneTimeSecret.SigningSecretWarning);
    }

    [Theory]
    [InlineData("Json")]
    [InlineData("Yaml")]
    [InlineData("Csv")]
    public void The_machine_formats_leave_a_signing_secret_to_their_document(string format)
    {
        using OutputCapture capture = new(Enum.Parse<OutputFormat>(format));

        OneTimeSecret.Write(capture.Writer, Secret, OneTimeSecret.SigningSecretLabel, OneTimeSecret.SigningSecretWarning);

        Assert.Equal(string.Empty, capture.Stdout);
        Assert.Equal(string.Empty, capture.Stderr);
    }

    [Fact]
    public void A_lost_answer_names_the_thing_that_may_have_been_created()
    {
        TimeoutException lost = new("The answer never came.");

        CliException ex = OneTimeSecret.MaybeCreated(lost, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>");

        Assert.Equal("The request did not complete, so it is not known whether the webhook was created.", ex.Message);
        Assert.Equal(ExitCodes.ServerError, ex.ExitCode);
        Assert.Equal(
            "A webhook may have been created without its secret reaching you; `kyberware webhooks list` shows it, and "
                + "`kyberware webhooks remove <webhook>` removes it.",
            ex.Hint);
        Assert.Same(lost, ex.InnerException);
    }

    [Fact]
    public void The_key_overload_keeps_its_texts()
    {
        TimeoutException lost = new("The answer never came.");

        CliException ex = OneTimeSecret.MaybeCreated(lost, "kyberware keys list", "kyberware keys revoke <prefix>");

        Assert.Equal("The request did not complete, so it is not known whether the key was created.", ex.Message);
        Assert.Equal(
            "A key may have been created without its secret reaching you; `kyberware keys list` shows it, and "
                + "`kyberware keys revoke <prefix>` removes it.",
            ex.Hint);
    }

    [Fact]
    public void A_cancelled_webhook_request_exits_with_130_and_the_webhook_hint()
    {
        OperationCanceledException cancelled = new();

        CliException ex = OneTimeSecret.MaybeCreated(cancelled, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>");

        Assert.Equal("The command was cancelled.", ex.Message);
        Assert.Equal(ExitCodes.Cancelled, ex.ExitCode);
        Assert.StartsWith("A webhook may have been created", ex.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_before_anything_was_sent_is_kept_as_it_is_by_both_overloads()
    {
        CliException notSent = new("You are not signed in: there is no stored sign-in.", ExitCodes.Unauthorized, "Sign in with `kyberware login`.")
        {
            RequestNotSent = true,
        };

        Assert.Same(notSent, OneTimeSecret.MaybeCreated(notSent, "kyberware keys list", "kyberware keys revoke <prefix>"));
        Assert.Same(notSent, OneTimeSecret.MaybeCreated(notSent, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>"));
    }

    [Fact]
    public void A_redirect_is_kept_as_it_is_by_the_thing_overload()
    {
        CliException redirect = new("The server redirected the request.", ExitCodes.ServerError, "Check the address.") { IsRedirect = true };

        Assert.Same(redirect, OneTimeSecret.MaybeCreated(redirect, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>"));
    }

    [Theory]
    [InlineData(502)]
    [InlineData(504)]
    public void A_gateway_answer_keeps_its_translation_and_adds_the_hint(int status)
    {
        KyberwareApiException gateway = new("POST", "/api/v1/webhooks", status, null, null);

        CliException webhook = OneTimeSecret.MaybeCreated(gateway, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>");
        CliException key = OneTimeSecret.MaybeCreated(gateway, "kyberware keys list", "kyberware keys revoke <prefix>");

        CliError translated = ProblemTranslator.Translate(gateway);
        Assert.Equal(translated.Message, webhook.Message);
        Assert.Equal(translated.ExitCode, webhook.ExitCode);
        Assert.Equal(ExitCodes.ServerError, webhook.ExitCode);
        Assert.Equal(
            "A webhook may have been created without its secret reaching you; `kyberware webhooks list` shows it, and "
                + "`kyberware webhooks remove <webhook>` removes it.",
            webhook.Hint);
        Assert.Same(gateway, webhook.InnerException);
        Assert.Equal(translated.Message, key.Message);
        Assert.StartsWith("A key may have been created", key.Hint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public void Any_other_answer_keeps_its_translation_without_the_hint(int status)
    {
        KyberwareApiException answered = new("POST", "/api/v1/webhooks", status, null, null);

        CliException ex = OneTimeSecret.MaybeCreated(answered, "webhook", "kyberware webhooks list", "kyberware webhooks remove <webhook>");

        CliError translated = ProblemTranslator.Translate(answered);
        Assert.Equal(translated.Message, ex.Message);
        Assert.Equal(translated.Hint, ex.Hint);
        Assert.Equal(translated.ExitCode, ex.ExitCode);
        Assert.Same(answered, ex.InnerException);
    }

    /// <summary>An idempotency conflict as the server answers a repeated create.</summary>
    private static KyberwareApiException Conflict(string? reason, string? issuedPrefix, string? issuedId)
    {
        List<(string Name, string Value)> members = [];
        if (reason is not null)
        {
            members.Add(("reason", reason));
        }

        if (issuedPrefix is not null)
        {
            members.Add(("issued_prefix", issuedPrefix));
        }

        if (issuedId is not null)
        {
            members.Add(("issued_id", issuedId));
        }

        ApiProblem problem = new()
        {
            Type = ProblemCodes.IdempotencyConflict,
            Status = 409,
            Extensions = Extensions([.. members]),
        };
        return new KyberwareApiException("POST", "/api/v1/api-keys", 409, problem, null);
    }

    /// <summary>Problem extension members with string values.</summary>
    private static Dictionary<string, JsonElement> Extensions(params (string Name, string Value)[] members)
    {
        Dictionary<string, JsonElement> extensions = new(StringComparer.Ordinal);
        foreach ((string name, string value) in members)
        {
            extensions[name] = JsonSerializer.SerializeToElement(value);
        }

        return extensions;
    }
}
