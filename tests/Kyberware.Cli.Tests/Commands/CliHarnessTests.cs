using System.Net;
using System.Text;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Infrastructure.Editing;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>The harness additions the link command tests build on.</summary>
public sealed class CliHarnessTests
{
    [Fact]
    public async Task Method_routes_win_over_path_routes_and_a_sequence_repeats_its_last_answer()
    {
        using CliHarness cli = new();
        cli.Answer("/api/v1/links", HttpStatusCode.OK, LinkFixtures.Page());
        cli.AnswerSequence(
            HttpMethod.Post,
            "/api/v1/links",
            () => CliHarness.ProblemResponse(HttpStatusCode.ServiceUnavailable, "dependency-unavailable"),
            () => CliHarness.JsonResponse(HttpStatusCode.Created, LinkFixtures.Link()));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        await api.GetAsync<PagedResponse<LinkResponse>>("/api/v1/links", null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<KyberwareApiException>(() => api.SendAsync(HttpMethod.Post, "/api/v1/links", null, TestContext.Current.CancellationToken));
        await api.SendAsync(HttpMethod.Post, "/api/v1/links", null, TestContext.Current.CancellationToken);
        await api.SendAsync(HttpMethod.Post, "/api/v1/links", null, TestContext.Current.CancellationToken);

        Assert.Equal(4, cli.Requests.Count);
    }

    [Theory]
    [InlineData("GET", "/api/v1/links?include_quarantined=true&limit=200", true)]
    [InlineData("DELETE", "/base/api/v1/apps/0193a7c2-5b1e-7c3d-9f00-1234567890ab/sdk-keys/0193a7c2-5b1e-7c3d-9f00-1234567890ac", true)]
    [InlineData("GET", "/openid/authorize?anything=1", true)] // Not a request to the management API.
    [InlineData("GET", "/api/v1/links?includeArchived=true", false)]
    [InlineData("GET", "/api/v1/analytics/funnels?grain=day", false)]
    [InlineData("PUT", "/api/v1/links", false)]
    [InlineData("GET", "/api/v1/campaign", false)]
    public void A_request_that_the_management_api_does_not_have_fails_the_run(string method, string path, bool isKnown)
    {
        CapturedRequest request = new(new HttpMethod(method), new Uri(CliHarness.Server + path), [], ContentType: null, Body: null);

        Exception? failure = Record.Exception(() => ApiDocument.AssertHas([request]));

        Assert.Equal(isKnown, failure is null);
    }

    [Fact]
    public async Task A_problem_answer_carries_the_full_type_the_errors_the_reason_and_the_wait()
    {
        using HttpResponseMessage response = CliHarness.ProblemResponse(
            HttpStatusCode.Conflict,
            "idempotency-conflict",
            "Busy.",
            new Dictionary<string, string[]> { ["routing_rules[0].id"] = ["Required."] },
            TimeSpan.FromSeconds(3),
            "in_progress");

        ApiProblem? problem = ApiProblem.TryParse(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(problem);
        Assert.Equal("https://kyberware.net/problems/idempotency-conflict", problem.Type);
        Assert.Equal("Busy.", problem.Detail);
        Assert.Equal(new[] { "Required." }, problem.Errors["routing_rules[0].id"]);
        Assert.Equal("in_progress", problem.GetExtensionString("reason"));
        Assert.Equal(TimeSpan.FromSeconds(3), response.Headers.RetryAfter?.Delta);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task An_ndjson_answer_can_break_off_after_its_lines()
    {
        using HttpResponseMessage whole = CliHarness.NdjsonResponse(["{\"ok\":true}", "{\"ok\":false}"]);
        using HttpResponseMessage broken = CliHarness.NdjsonResponse(["{\"ok\":true}"], breakAfter: true);

        string text = await whole.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        await using Stream stream = await broken.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        using StreamReader reader = new(stream, Encoding.UTF8);
        string? first = await reader.ReadLineAsync(TestContext.Current.CancellationToken);

        Assert.Equal("{\"ok\":true}\n{\"ok\":false}\n", text);
        Assert.Equal("application/x-ndjson", whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"ok\":true}", first);
        await Assert.ThrowsAsync<IOException>(async () => await reader.ReadLineAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_fixed_clock_reaches_every_environment_and_context()
    {
        using CliHarness cli = new();
        cli.Now = new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero);
        cli.LocalTimeZone = FixedTimeProvider.CentralTestZone();

        CliContext context = cli.CreateContext();
        cli.Interactive = true;
        CliEnvironment interactive = cli.CreateEnvironment();

        Assert.Equal(cli.Now, context.Now);
        Assert.Equal("Test/Central", context.LocalTimeZone.Id);
        Assert.Equal(cli.Now, interactive.Clock.GetUtcNow());
        Assert.Equal("Test/Central", interactive.Clock.LocalTimeZone.Id);
    }

    [Fact]
    public async Task The_services_of_a_run_are_the_harness_fakes()
    {
        using CliHarness cli = new() { StdinBytes = [1, 2, 3] };
        CliContext context = cli.CreateContext();

        await using (Stream output = context.OpenStandardOutput())
        {
            await output.WriteAsync(new byte[] { 7, 8 }, TestContext.Current.CancellationToken);
        }

        await using Stream input = context.OpenStandardInput();
        byte[] read = new byte[3];
        await input.ReadExactlyAsync(read, TestContext.Current.CancellationToken);
        await context.Delay(TimeSpan.FromSeconds(9), TestContext.Current.CancellationToken);
        string directory = context.CreateTempDirectory("kyberware-edit-");
        IExternalEditor editor = context.CreateEditor();

        Assert.Equal(new byte[] { 7, 8 }, cli.StdoutBytes.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, read);
        Assert.Equal(new[] { TimeSpan.FromSeconds(9) }, cli.Delays);
        Assert.Equal(new[] { directory }, cli.TempDirectories);
        Assert.StartsWith(cli.ScratchPath, directory, StringComparison.Ordinal);
        Assert.True(Directory.Exists(directory));
        Assert.Same(cli.Editor, editor);
        Assert.Same(cli.Interrupts, context.Interrupts);
    }

    [Fact]
    public async Task The_fake_editor_plays_its_rounds_and_records_what_it_was_shown()
    {
        using CliHarness cli = new();
        string path = cli.WriteFile("rules.yaml", "rules: []\n");
        cli.Editor
            .Edit(text => text + "# edited\n", elapsed: TimeSpan.FromMilliseconds(200))
            .WriteBytes([0xFF, 0xFE], exitCode: 1);

        EditorRun first = await cli.Editor.EditAsync(path, TestContext.Current.CancellationToken);
        EditorRun second = await cli.Editor.EditAsync(path, TestContext.Current.CancellationToken);
        EditorRun third = await cli.Editor.EditAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(new EditorRun(0, TimeSpan.FromMilliseconds(200)), first);
        Assert.Equal(1, second.ExitCode);
        Assert.Equal(0, third.ExitCode);
        Assert.Equal("rules: []\n", cli.Editor.Shown[0]);
        Assert.Equal("rules: []\n# edited\n", cli.Editor.Shown[1]);
        Assert.Equal(new byte[] { 0xFF, 0xFE }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(0, cli.Editor.RoundsLeft);
    }
}
