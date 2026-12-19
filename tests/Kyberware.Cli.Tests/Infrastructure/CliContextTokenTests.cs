using System.Collections.Concurrent;
using System.Net;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// How <see cref="CliContext"/> resolves a profile that signs in with single sign-on, builds its clients, and routes
/// the diagnostics of its clients while a panel owns the terminal.
/// </summary>
public sealed class CliContextTokenTests
{
    [Fact]
    public async Task A_single_sign_on_profile_gets_its_token_source_with_the_profile_its_settings_and_the_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        CliContext context = cli.CreateContext();

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        (string name, ProfileSettings settings, Uri server) = Assert.Single(cli.TokenSourceRequests);
        Assert.Equal(ProfileNames.Default, name);
        Assert.Equal(ProfileSettings.OidcSignIn, settings.SignIn);
        Assert.Equal(CliHarness.Server, settings.Server);
        Assert.Equal(ServerAddress.Parse(CliHarness.Server), server);
        Assert.Same(cli.Tokens, profile.Tokens);
        Assert.Null(profile.Credential);
        Assert.Equal(cli.Store.Name, profile.CredentialSource);
        Assert.Equal(CredentialKind.Token, profile.Kind);
        Assert.Equal(CredentialKind.Token, context.CredentialKind);
        Assert.Equal(0, cli.Tokens!.GetCalls);
        Assert.Empty(cli.Requests);
        Assert.DoesNotContain(FakeTokenSource.AccessToken, profile.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_left_in_the_store_is_not_checked_or_sent_for_a_single_sign_on_profile()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        await cli.Store.SaveAsync(ProfileNames.Default, CliHarness.OtherApiKey, TestContext.Current.CancellationToken);
        CliContext context = cli.CreateContext();

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        Assert.Null(profile.Credential);
        Assert.Same(cli.Tokens, profile.Tokens);
        Assert.Equal(CredentialKind.Token, context.CredentialKind);
    }

    [Fact]
    public async Task The_api_key_variable_wins_and_no_token_source_is_asked()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        CliContext context = cli.CreateContext();

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        Assert.Equal(CliHarness.ApiKey, profile.Credential);
        Assert.Null(profile.Tokens);
        Assert.Equal(ResolvedProfile.EnvironmentSource, profile.CredentialSource);
        Assert.Equal(CredentialKind.ApiKey, profile.Kind);
        Assert.Equal(CredentialKind.ApiKey, context.CredentialKind);
        Assert.Empty(cli.TokenSourceRequests);
    }

    [Fact]
    public async Task A_sign_in_of_another_server_is_not_sent_there()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        CliContext context = cli.CreateContext("--server", "https://other.example.test");
        string address = ServerAddress.Format(ServerAddress.Parse("https://other.example.test"));

        CliException ex = await Assert.ThrowsAsync<CliException>(
            () => context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(
            "The stored sign-in of profile default belongs to " + CliHarness.Server + ", so it is not sent to " + address + ".",
            ex.Message);
        Assert.Equal(
            "Sign in to that server with `kyberware login --server " + address + " --profile <name>`, or set KYBERWARE_API_KEY.",
            ex.Hint);
        Assert.Empty(cli.TokenSourceRequests);
    }

    [Fact]
    public async Task A_command_that_needs_no_credential_runs_without_the_sign_in_of_another_server()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        CliContext context = cli.CreateContext("--server", "https://other.example.test");

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: false, TestContext.Current.CancellationToken);

        Assert.Null(profile.Tokens);
        Assert.Null(profile.Credential);
        Assert.Equal(ResolvedProfile.NoCredential, profile.CredentialSource);
        Assert.Equal(CredentialKind.None, context.CredentialKind);
        Assert.Empty(cli.TokenSourceRequests);
    }

    [Fact]
    public async Task An_api_key_profile_on_another_server_keeps_its_text()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext("--server", "https://other.example.test");

        CliException ex = await Assert.ThrowsAsync<CliException>(
            () => context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.StartsWith("The stored key of profile default belongs to ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_token_source_the_profile_is_not_signed_in()
    {
        using CliHarness cli = new() { NoTokenSource = true };
        await cli.SeedSignedInWithTokensAsync();
        CliContext context = cli.CreateContext();

        CliException ex = await Assert.ThrowsAsync<CliException>(
            () => context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, ex.ExitCode);
        Assert.Equal("You are not signed in: there is no stored API key.", ex.Message);
        Assert.Equal("Sign in with `kyberware login`, or set KYBERWARE_API_KEY.", ex.Hint);
        Assert.Single(cli.TokenSourceRequests);
    }

    [Fact]
    public async Task An_api_key_profile_is_an_api_key_session()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext();
        Assert.Equal(CredentialKind.None, context.CredentialKind);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        Assert.Equal(CredentialKind.ApiKey, profile.Kind);
        Assert.Equal(CredentialKind.ApiKey, context.CredentialKind);
        Assert.Null(profile.Tokens);
    }

    [Fact]
    public async Task The_client_of_a_single_sign_on_profile_sends_the_tokens_of_its_source()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerTenant();
        CliContext context = cli.CreateContext();
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        TenantResponse tenant = await api.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, TestContext.Current.CancellationToken);

        Assert.Equal("acme", tenant.Slug);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertNoSecretLeaked();
        Assert.Equal(1, cli.Tokens!.GetCalls);
    }

    [Fact]
    public async Task A_route_receives_the_verbose_lines_and_notices_of_every_client_until_it_ends()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        FakeTokenSource tokens = cli.Tokens!;
        tokens.RenewalNotice = "The renewed sign-in of profile default could not be stored, so the next command may ask you to sign in again.";
        cli.AnswerSequence(
            HttpMethod.Get,
            AuthCommands.TenantPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(12)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, CliHarness.TenantJson),
            () => CliHarness.ProblemResponse(HttpStatusCode.Unauthorized, "https://tools.ietf.org/html/rfc9110#section-15.5.2"),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, CliHarness.TenantJson));
        CliContext context = cli.CreateContext("--verbose");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        KyberwareApiClient before = context.CreateApiClient(profile);
        ConcurrentQueue<string> verbose = new();
        ConcurrentQueue<string> notices = new();

        using (context.RouteDiagnostics(new DiagnosticRoute(verbose.Enqueue, notices.Enqueue)))
        {
            // A rate limit: the wait is announced and the retry logged, by the client built before the route.
            _ = await before.GetAsync<TenantResponse>(
                AuthCommands.TenantPath, null, TestContext.Current.CancellationToken, retryOnRateLimit: true);

            // A renewal: the source writes its note through the log of the client built after the route.
            KyberwareApiClient after = context.CreateApiClient(profile, noticesToStandardError: true);
            _ = await after.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, TestContext.Current.CancellationToken);

            context.WriteVerbose("Written directly by the owner of the route.");
            context.Output.Info("Shown directly by the owner of the route.");
        }

        Assert.Equal(
            new[]
            {
                "Waiting 12 seconds before trying again (the server's rate limit was reached).",
                "The renewed sign-in of profile default could not be stored, so the next command may ask you to sign in again.",
            },
            notices);
        Assert.Contains(verbose, line => line.StartsWith("GET /api/v1/tenants/me → 429", StringComparison.Ordinal));
        Assert.Contains("Retrying GET /api/v1/tenants/me in 12 s (attempt 2 of 3).", verbose);
        Assert.Contains(verbose, line => line.StartsWith("GET /api/v1/tenants/me → 401", StringComparison.Ordinal));
        Assert.Contains(KyberwareApiClient.RenewedTokenLine, verbose);
        Assert.Equal(new[] { "Written directly by the owner of the route." }, cli.StderrLines);
        Assert.Contains("Shown directly by the owner of the route.", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Waiting", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("renewed sign-in", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
        cli.AssertNoSecretLeaked();

        // The route ended: the lines go to the terminal again.
        int routed = verbose.Count;
        cli.Answer(HttpMethod.Get, "/api/v1/tenants/other", HttpStatusCode.OK, CliHarness.TenantJson);
        _ = await before.GetAsync<TenantResponse>("/api/v1/tenants/other", null, TestContext.Current.CancellationToken);
        Assert.Equal(routed, verbose.Count);
        Assert.Contains("GET /api/v1/tenants/other → 200", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_verbose_a_route_receives_no_verbose_lines()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerTenant();
        CliContext context = cli.CreateContext();
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        ConcurrentQueue<string> verbose = new();

        using (context.RouteDiagnostics(new DiagnosticRoute(verbose.Enqueue, _ => { })))
        {
            _ = await context.CreateApiClient(profile).GetAsync<TenantResponse>(
                AuthCommands.TenantPath, null, TestContext.Current.CancellationToken);
        }

        Assert.Empty(verbose);
        TokenSourceLog log = Assert.Single(cli.Tokens!.Logs);
        Assert.Null(log.Verbose);
    }

    [Fact]
    public void A_second_route_is_refused_while_one_is_in_effect_and_allowed_after_it()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        DiagnosticRoute route = new(_ => { }, _ => { });

        IDisposable first = context.RouteDiagnostics(route);
        Assert.Throws<InvalidOperationException>(() => context.RouteDiagnostics(new DiagnosticRoute(_ => { }, _ => { })));
        first.Dispose();
        first.Dispose();

        using IDisposable second = context.RouteDiagnostics(route);
        Assert.Throws<InvalidOperationException>(() => context.RouteDiagnostics(route));
    }

    [Fact]
    public async Task A_prompt_on_standard_error_asks_there()
    {
        using CliHarness cli = new();
        cli.Prompt.Answers.Enqueue("https://localhost/callback?code=x");
        cli.Prompt.Answers.Enqueue("yes");
        CliContext context = cli.CreateContext();

        string pasted = await context.PromptOn(context.Stderr).AskAsync("Paste the address:", TestContext.Current.CancellationToken);
        string answered = await context.Prompt.AskAsync("Continue?", TestContext.Current.CancellationToken);

        Assert.Equal("https://localhost/callback?code=x", pasted);
        Assert.Equal("yes", answered);
        Assert.Equal(new[] { ScriptedPrompt.StandardError, ScriptedPrompt.StandardOutput }, cli.Prompt.QuestionStreams);
    }

    [Fact]
    public void The_context_takes_its_key_input_and_browser_from_the_services()
    {
        using CliHarness cli = new();

        CliContext context = cli.CreateContext();

        Assert.Same(cli.Keys, context.KeyInput);
        Assert.Same(cli.Browser, context.Browser);
    }
}
