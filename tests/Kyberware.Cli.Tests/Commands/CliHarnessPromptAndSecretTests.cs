using System.Net;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>The harness additions of part 6: optional questions, Ctrl+C at a question and one-time secrets.</summary>
public sealed class CliHarnessPromptAndSecretTests
{
    /// <summary>A new SDK key secret of the right shape.</summary>
    private const string NewSecret = "kybsdk_SdKy1234_" + "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";

    [Fact]
    public async Task An_optional_question_takes_the_next_answer_and_an_empty_one_means_the_default()
    {
        ScriptedPrompt prompt = new();
        prompt.Answers.Enqueue(string.Empty);
        prompt.Answers.Enqueue("winter");
        prompt.Answers.Enqueue(string.Empty);

        string first = await prompt.AskOptionalAsync("Slug (Enter for a generated one):", string.Empty, TestContext.Current.CancellationToken);
        string second = await prompt.AskOptionalAsync("Slug (Enter for a generated one):", string.Empty, TestContext.Current.CancellationToken);
        string third = await prompt.AskOptionalAsync("Title:", "Autumn sale", TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, first);
        Assert.Equal("winter", second);
        Assert.Equal("Autumn sale", third);
        Assert.Equal(
            new[] { "Slug (Enter for a generated one):", "Slug (Enter for a generated one):", "Title:" },
            prompt.Questions);
        Assert.Equal(("Title:", "Autumn sale"), prompt.OptionalQuestions[2]);
        Assert.Empty(prompt.Answers);
    }

    [Fact]
    public async Task The_interruption_runs_once_at_the_next_question_and_cancels_it()
    {
        ScriptedPrompt prompt = new();
        int interruptions = 0;
        prompt.OnNextQuestion = () => interruptions++;
        prompt.Confirmations.Enqueue(true);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => prompt.AskAsync("Domain for your short links, for example go.example.com:", TestContext.Current.CancellationToken));
        bool answer = await prompt.ConfirmAsync("Create your first short link now?", true, TestContext.Current.CancellationToken);

        Assert.Equal(1, interruptions);
        Assert.True(answer);
        Assert.Null(prompt.OnNextQuestion);
        Assert.Equal(
            new[] { "Domain for your short links, for example go.example.com:", "Create your first short link now?" },
            prompt.Questions);
    }

    [Fact]
    public async Task Ctrl_C_at_a_question_of_a_command_ends_it_with_130()
    {
        using CliHarness cli = new() { Interactive = true };
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(new[] { "API key:" }, cli.Prompt.Questions);
        Assert.Contains("✗ The command was cancelled.", cli.StderrLines);
        Assert.Equal([OidcConstants.AuthConfigPath], cli.Requests.Select(request => request.Uri.AbsolutePath));
        Assert.Equal(0, cli.Store.Count);
        Assert.NotNull(cli.Cancellation);
        Assert.True(cli.Cancellation.IsCancellationRequested);
        Assert.Null(cli.Prompt.OnNextQuestion);
    }

    [Fact]
    public async Task An_interruption_uses_the_cancellation_the_test_set()
    {
        using CancellationTokenSource cancellation = new();
        using CliHarness cli = new() { Interactive = true, Cancellation = cancellation };
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Same(cancellation, cli.Cancellation);
        Assert.True(cancellation.IsCancellationRequested);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    public void A_secret_written_once_passes(string format)
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext("--output", format);

        OneTimeSecret.Write(context.Output, NewSecret);
        if (context.IsMachineFormat)
        {
            context.Output.WriteObject(new Dictionary<string, string>(StringComparer.Ordinal) { ["secret"] = NewSecret });
        }

        cli.AssertSecretShownOnce(NewSecret);
    }

    [Fact]
    public void A_secret_shown_twice_fails()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();

        OneTimeSecret.Write(context.Output, NewSecret);
        context.Output.Info("Your key is " + NewSecret + ".");

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => cli.AssertSecretShownOnce(NewSecret));
    }

    [Fact]
    public void A_secret_on_standard_error_fails()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();

        OneTimeSecret.Write(context.Output, NewSecret);
        context.Output.Warning("Key " + NewSecret);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => cli.AssertSecretShownOnce(NewSecret));
    }

    [Fact]
    public async Task A_secret_in_a_credential_store_fails()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        OneTimeSecret.Write(context.Output, NewSecret);

        await cli.FileStore.SaveAsync(ProfileNames.Default, NewSecret, TestContext.Current.CancellationToken);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => cli.AssertSecretShownOnce(NewSecret));
    }

    [Fact]
    public void A_secret_in_the_configuration_directory_fails()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        OneTimeSecret.Write(context.Output, NewSecret);

        Directory.CreateDirectory(cli.ConfigDirectory);
        File.WriteAllText(Path.Combine(cli.ConfigDirectory, "config.json"), "{\"key\":\"" + NewSecret + "\"}");

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => cli.AssertSecretShownOnce(NewSecret));
    }

    [Fact]
    public async Task A_secret_sent_to_the_server_fails()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, "/api/v1/links", HttpStatusCode.Created, "{}");
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext();
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        OneTimeSecret.Write(context.Output, NewSecret);

        await context.CreateApiClient(profile).SendAsync<Dictionary<string, string>, Dictionary<string, string>>(
            HttpMethod.Post,
            "/api/v1/links",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["note"] = NewSecret },
            null,
            TestContext.Current.CancellationToken);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => cli.AssertSecretShownOnce(NewSecret));
    }
}
