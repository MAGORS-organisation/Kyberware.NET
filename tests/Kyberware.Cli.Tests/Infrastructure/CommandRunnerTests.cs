using System.Globalization;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Cli.Tests.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>How <see cref="CommandRunner"/> turns the failures of a command into a message and an exit code.</summary>
public sealed class CommandRunnerTests : IDisposable
{
    private readonly ScratchDirectory _scratch = new();
    private readonly StringWriter _stdout = new(CultureInfo.InvariantCulture);
    private readonly StringWriter _stderr = new(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Success_returns_the_exit_code_of_the_command()
    {
        CliContext context = CreateContext();

        int exit = await CommandRunner.RunAsync(context, _ => Task.FromResult(ExitCodes.Success), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(_stderr.ToString());
    }

    [Fact]
    public async Task Cancellation_by_the_user_ends_with_exit_code_130()
    {
        CliContext context = CreateContext();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        int exit = await CommandRunner.RunAsync(context, Task.FromCanceled<int>, cancellation.Token);

        Assert.Equal(130, exit);
        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(new[] { "✗ The command was cancelled." }, OutputCapture.Lines(_stderr.ToString()));
        Assert.Empty(_stdout.ToString());
    }

    [Fact]
    public async Task A_cli_failure_shows_its_message_and_hint_and_ends_with_its_exit_code()
    {
        CliContext context = CreateContext();

        int exit = await CommandRunner.RunAsync(
            context,
            _ => throw new CliException("There is no profile named ci.", ExitCodes.NotFound, "`kyberware profile list` shows the profiles."),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            new[] { "✗ There is no profile named ci.", "  `kyberware profile list` shows the profiles." },
            OutputCapture.Lines(_stderr.ToString()));
        Assert.Empty(_stdout.ToString());
    }

    [Theory]
    [InlineData(400, ExitCodes.InvalidData)]
    [InlineData(401, ExitCodes.Unauthorized)]
    [InlineData(403, ExitCodes.Unauthorized)]
    [InlineData(404, ExitCodes.NotFound)]
    [InlineData(409, ExitCodes.InvalidData)]
    [InlineData(422, ExitCodes.InvalidData)]
    [InlineData(429, ExitCodes.ServerError)]
    [InlineData(500, ExitCodes.ServerError)]
    [InlineData(503, ExitCodes.ServerError)]
    public async Task An_api_failure_ends_with_the_exit_code_of_its_status(int status, int exitCode)
    {
        CliContext context = CreateContext();

        int exit = await CommandRunner.RunAsync(
            context,
            _ => throw new KyberwareApiException("GET", "/api/v1/links", status, null, null),
            TestContext.Current.CancellationToken);

        Assert.Equal(exitCode, exit);
        Assert.StartsWith("✗ ", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stdout.ToString());
    }

    [Fact]
    public async Task Verbose_adds_the_request_the_status_the_problem_type_and_the_trace_id()
    {
        CliContext context = CreateContext("--verbose");

        int exit = await CommandRunner.RunAsync(context, _ => throw SlugTaken(), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string stderr = _stderr.ToString();
        Assert.Contains(
            "The server answered POST /api/v1/links with HTTP 409 (problem type " + ProblemCodes.SlugTaken + ").",
            stderr,
            StringComparison.Ordinal);
        Assert.Contains("Trace ID: 00-4bf92f35-01", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_verbose_the_status_and_the_trace_id_stay_out()
    {
        CliContext context = CreateContext();

        int exit = await CommandRunner.RunAsync(context, _ => throw SlugTaken(), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string stderr = _stderr.ToString();
        Assert.StartsWith("✗ That slug is already in use on this domain.", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP 409", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("00-4bf92f35-01", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_session_words_a_refusal_of_a_factory_for_its_role()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default, "--verbose");
        List<AccessRequirement> asked = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access =>
            {
                asked.Add(access);
                return ("This sign-in may not " + access.Action + ".", "Ask the administrator of the identity provider.");
            },
            forTokenStatus: null);
        CliException refusal = AccessDenied.ReadDomains(Forbidden());

        int exit = await CommandRunner.RunAsync(context, _ => Task.FromException<int>(refusal), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            new[]
            {
                "✗ This sign-in may not read domains.",
                "  The server answered GET /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110#section-15.5.4).",
                "  Ask the administrator of the identity provider.",
                "  Trace ID: 00-trace",
            },
            cli.StderrLines);
        Assert.Same(refusal.Access, Assert.Single(asked));
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_token_session_keeps_the_alternative_in_front_of_the_hint()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Ask the administrator."),
            forTokenStatus: null);

        int exit = await CommandRunner.RunAsync(
            context,
            _ => Task.FromException<int>(
                AccessDenied.InstanceOperator("list workspaces", Forbidden(), "`kyberware workspace show` shows your own workspace.")),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            new[]
            {
                "✗ This sign-in may not list workspaces.",
                "  `kyberware workspace show` shows your own workspace. Ask the administrator.",
            },
            cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_words_another_failure_caused_by_a_403()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default, "--verbose");
        List<(int Status, string Flag)> asked = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            forToken: null,
            (status, flag) =>
            {
                asked.Add((status, flag));
                return ("This sign-in may not do that.", "Ask the administrator.");
            });
        CliException missingScope = new(
            "This key has no links:write scope.",
            ExitCodes.Unauthorized,
            "Use a key with the links:write scope.",
            Forbidden());

        int exit = await CommandRunner.RunAsync(context, _ => Task.FromException<int>(missingScope), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            new[]
            {
                "✗ This sign-in may not do that.",
                "  The server answered GET /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110#section-15.5.4).",
                "  Ask the administrator.",
                "  Trace ID: 00-trace",
            },
            cli.StderrLines);
        Assert.Equal(new[] { (403, string.Empty) }, asked);
    }

    [Fact]
    public async Task A_token_session_keeps_a_failure_that_no_403_caused()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            _ => ("Worded.", "Worded hint."),
            (_, _) => ("Worded.", "Worded hint."));
        KyberwareApiException notFound = new("GET", "/api/v1/links/autumn", 404, null, null);

        int exit = await CommandRunner.RunAsync(
            context,
            _ => throw new CliException("There is no link autumn.", ExitCodes.NotFound, "`kyberware links list` shows the links.", notFound),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(new[] { "✗ There is no link autumn.", "  `kyberware links list` shows the links." }, cli.StderrLines);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_token_session_words_a_refused_request_with_the_chosen_profile(int status)
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, "ci", "--verbose", "--profile", "ci");
        List<(int Status, string Flag)> asked = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            forToken: null,
            (refused, flag) =>
            {
                asked.Add((refused, flag));
                return ("The sign-in was refused.", "Sign in again with `kyberware login" + flag + "`.");
            });

        int exit = await CommandRunner.RunAsync(
            context,
            _ => throw Refused(status),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            new[]
            {
                "✗ The sign-in was refused.",
                "  " + CommandRunner.DescribeRequest(Refused(status)),
                "  Sign in again with `kyberware login --profile ci`.",
                "  Trace ID: 00-trace",
            },
            cli.StderrLines);
        Assert.Equal(new[] { (status, " --profile ci") }, asked);
    }

    [Fact]
    public async Task A_token_session_names_a_profile_that_the_environment_chose()
    {
        using CliHarness cli = new();
        cli.Variables[CliEnvironment.ProfileVariable] = "ci";
        CliContext context = await TokenSessionAsync(cli, "ci");
        List<string> flags = [];
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            forToken: null,
            (_, flag) =>
            {
                flags.Add(flag);
                return null;
            });

        _ = await CommandRunner.RunAsync(context, _ => throw Refused(401), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { " --profile ci" }, flags);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_token_session_without_a_wording_keeps_the_translated_texts(int status)
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);
        CliError translated = ProblemTranslator.Translate(Refused(status));

        int exit = await CommandRunner.RunAsync(context, _ => throw Refused(status), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(new[] { "✗ " + translated.Message, "  " + translated.Hint }, cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_without_a_wording_keeps_the_texts_of_another_failure_caused_by_a_403()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, ProfileNames.Default);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);

        int exit = await CommandRunner.RunAsync(
            context,
            _ => throw new CliException("This key has no links:write scope.", ExitCodes.Unauthorized, "Use another key.", Forbidden()),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(new[] { "✗ This key has no links:write scope.", "  Use another key." }, cli.StderrLines);
    }

    [Fact]
    public async Task A_token_session_without_a_wording_keeps_the_profile_hint_of_a_401()
    {
        using CliHarness cli = new();
        CliContext context = await TokenSessionAsync(cli, "ci", "--profile", "ci");
        using IDisposable wording = AccessDenied.ReplaceTokenWording(forToken: null, forTokenStatus: null);

        int exit = await CommandRunner.RunAsync(context, _ => throw Refused(401), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal("  Sign in to this profile with `kyberware login --profile ci`.", cli.StderrLines[^1]);
    }

    [Fact]
    public async Task An_api_key_session_keeps_the_api_key_texts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext();
        _ = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        Assert.Equal(CredentialKind.ApiKey, context.CredentialKind);
        using IDisposable wording = AccessDenied.ReplaceTokenWording(_ => ("Worded.", "Worded hint."), (_, _) => ("Worded.", "Worded hint."));

        int refusal = await CommandRunner.RunAsync(
            context,
            _ => Task.FromException<int>(AccessDenied.ReadDomains(Forbidden())),
            TestContext.Current.CancellationToken);
        string[] refusalLines = cli.StderrLines;
        cli.ClearOutput();
        int forbidden = await CommandRunner.RunAsync(context, _ => throw Refused(403), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, refusal);
        Assert.Equal(ExitCodes.Unauthorized, forbidden);
        Assert.Equal(
            new[]
            {
                "✗ This API key may not read domains: that needs a key with the domains:read scope.",
                "  `kyberware whoami` shows the key in use.",
            },
            refusalLines);
        CliError translated = ProblemTranslator.Translate(Refused(403));
        Assert.Equal(new[] { "✗ " + translated.Message, "  " + translated.Hint }, cli.StderrLines);
    }

    [Fact]
    public async Task Before_the_profile_is_resolved_there_is_no_token_session()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        CliContext context = cli.CreateContext();
        using IDisposable wording = AccessDenied.ReplaceTokenWording(_ => ("Worded.", "Worded hint."), (_, _) => ("Worded.", "Worded hint."));

        int exit = await CommandRunner.RunAsync(
            context,
            _ => Task.FromException<int>(AccessDenied.ReadDomains(null)),
            TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(CredentialKind.None, context.CredentialKind);
        Assert.Equal("✗ This API key may not read domains: that needs a key with the domains:read scope.", cli.StderrLines[0]);
    }

    public void Dispose()
    {
        _stdout.Dispose();
        _stderr.Dispose();
        _scratch.Dispose();
    }

    /// <summary>
    /// A context whose profile signs in with single sign-on (a fake token source), resolved as a command
    /// resolves it, so <see cref="CliContext.CredentialKind"/> is <see cref="CredentialKind.Token"/>.
    /// </summary>
    private static async Task<CliContext> TokenSessionAsync(CliHarness cli, string profile, params string[] args)
    {
        await cli.SeedSignedInWithTokensAsync(profile);
        CliContext context = cli.CreateContext(args);
        _ = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        Assert.Equal(CredentialKind.Token, context.CredentialKind);
        return context;
    }

    /// <summary>A 403 as the server's authentication pipeline answers it.</summary>
    private static KyberwareApiException Forbidden() => Refused(403);

    /// <summary>A 401 or 403 as the server's authentication pipeline answers it.</summary>
    private static KyberwareApiException Refused(int status) =>
        new(
            "GET",
            "/api/v1/domains",
            status,
            new ApiProblem
            {
                Type = status == 401 ? "https://tools.ietf.org/html/rfc9110#section-15.5.2" : "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                Title = status == 401 ? "Unauthorized" : "Forbidden",
                Status = status,
                TraceId = "00-trace",
            },
            null);

    private static KyberwareApiException SlugTaken() =>
        new(
            "POST",
            "/api/v1/links",
            409,
            new ApiProblem { Type = ProblemCodes.SlugTaken, Title = "The slug is taken.", Status = 409, TraceId = "00-4bf92f35-01" },
            null);

    /// <summary>A context over captured streams for a command line of global options.</summary>
    private CliContext CreateContext(params string[] args)
    {
        CliServices services = new()
        {
            Environment = _scratch.CreateEnvironment(),
            Stdout = _stdout,
            Stderr = _stderr,
            Stdin = TextReader.Null,
            HttpClients = () => throw new InvalidOperationException("No request is expected."),
            CredentialStores = _ => new InMemoryCredentialStore(),
        };

        RootCommand root = new();
        services.Options.AddTo(root);
        return new CliContext(services, root.Parse(args));
    }
}
