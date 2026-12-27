using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkUpdaterTests
{
    private const string ArchivePath = LinkFixtures.LinkPath + "/archive";

    [Fact]
    public async Task A_patch_sends_the_built_body_with_a_fresh_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Patch, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(version: 4));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        LinkResponse current = LinkTestSupport.Link();

        LinkUpdate update = await LinkUpdater.PatchAsync(
            context, api, current, link => new UpdateLinkRequest { Title = Change.To<string?>("New title"), ChangeNote = "v" + link.Version.ToString(CultureInfo.InvariantCulture) },
            readModifyWrite: false, retryOnConflict: true, "autumn", TestContext.Current.CancellationToken);

        Assert.Same(current, update.Before);
        Assert.Equal(4, update.After.Version);
        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Equal("""{"title":"New title","change_note":"v3"}""", request.Body);
        Assert.True(Guid.TryParseExact(request.Headers["Idempotency-Key"], "D", out _));
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task A_write_conflict_reads_the_link_again_rebuilds_the_body_and_sends_it_with_a_new_key()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Link(version: 6)));
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(version: 5));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        List<int> builtFrom = [];

        LinkUpdate update = await LinkUpdater.PatchAsync(
            context,
            api,
            LinkTestSupport.Link(),
            link =>
            {
                builtFrom.Add(link.Version);
                return new UpdateLinkRequest { ChangeNote = "from v" + link.Version.ToString(CultureInfo.InvariantCulture) };
            },
            readModifyWrite: true,
            retryOnConflict: true,
            "autumn",
            TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 3, 5 }, builtFrom);
        Assert.Equal(5, update.Before.Version);
        Assert.Equal(6, update.After.Version);
        List<CapturedRequest> patches = cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath);
        Assert.Equal(2, patches.Count);
        Assert.Equal("""{"change_note":"from v3"}""", patches[0].Body);
        Assert.Equal("""{"change_note":"from v5"}""", patches[1].Body);
        Assert.NotEqual(patches[0].Headers["Idempotency-Key"], patches[1].Headers["Idempotency-Key"]);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_write_conflict_is_reported_when_retries_are_off()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Patch, LinkFixtures.LinkPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        KyberwareApiException failure = await Assert.ThrowsAsync<KyberwareApiException>(() => LinkUpdater.PatchAsync(
            context, api, LinkTestSupport.Link(), _ => new UpdateLinkRequest { Title = Change.To<string?>("x") },
            readModifyWrite: false, retryOnConflict: false, "autumn", TestContext.Current.CancellationToken));

        Assert.True(LinkUpdater.IsWriteConflict(failure));
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_read_modify_write_warns_when_someone_else_wrote_in_between()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Patch, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(version: 5));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        await LinkUpdater.PatchAsync(
            context, api, LinkTestSupport.Link(), _ => new UpdateLinkRequest { Tags = Change.To<IReadOnlyList<string>?>(["q4"]) },
            readModifyWrite: true, retryOnConflict: true, "autumn", TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { "! The link changed on the server while this command ran (version 3 → 5). Check that nothing was overwritten with `kyberware links versions autumn`." },
            cli.StderrLines);
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 9)]
    public async Task No_warning_for_the_next_version_or_a_plain_write(bool readModifyWrite, int answeredVersion)
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Patch, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(version: answeredVersion));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        await LinkUpdater.PatchAsync(
            context, api, LinkTestSupport.Link(), _ => new UpdateLinkRequest { Title = Change.To<string?>("x") },
            readModifyWrite, retryOnConflict: true, "autumn", TestContext.Current.CancellationToken);

        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_quarantined_link_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        LinkResponse quarantined = LinkTestSupport.Link(json => json["quarantined_at"] = "2026-11-30T08:00:00+00:00");

        CliException patch = await Assert.ThrowsAsync<CliException>(() => LinkUpdater.PatchAsync(
            context, api, quarantined, _ => new UpdateLinkRequest { Title = Change.To<string?>("x") },
            readModifyWrite: false, retryOnConflict: true, "autumn", TestContext.Current.CancellationToken));
        CliException archive = await Assert.ThrowsAsync<CliException>(
            () => LinkUpdater.ArchiveAsync(context, api, quarantined, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.InvalidData, patch.ExitCode);
        Assert.Equal(ExitCodes.InvalidData, archive.ExitCode);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_archive_is_a_bodiless_post_with_a_key()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Post, ArchivePath, HttpStatusCode.OK, LinkFixtures.Link(json => SetArchived(json, 4)));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        LinkUpdate update = await LinkUpdater.ArchiveAsync(context, api, LinkTestSupport.Link(), TestContext.Current.CancellationToken);

        Assert.False(update.After.IsActive);
        CapturedRequest request = Assert.Single(cli.RequestsTo(HttpMethod.Post, ArchivePath));
        Assert.Null(request.Body);
        Assert.True(Guid.TryParseExact(request.Headers["Idempotency-Key"], "D", out _));
    }

    [Fact]
    public async Task An_archive_conflict_is_retried_once_with_a_new_key()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Post,
            ArchivePath,
            () => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Link(json => SetArchived(json, 5))));
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(version: 4));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        LinkUpdate update = await LinkUpdater.ArchiveAsync(context, api, LinkTestSupport.Link(), TestContext.Current.CancellationToken);

        Assert.Equal(4, update.Before.Version);
        Assert.False(update.After.IsActive);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, ArchivePath);
        Assert.Equal(2, posts.Count);
        Assert.NotEqual(posts[0].Headers["Idempotency-Key"], posts[1].Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task An_archive_conflict_with_a_link_archived_meanwhile_sends_nothing_more()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Post, ArchivePath, _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "write-conflict"));
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link(json => SetArchived(json, 4)));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        LinkUpdate update = await LinkUpdater.ArchiveAsync(context, api, LinkTestSupport.Link(), TestContext.Current.CancellationToken);

        Assert.False(update.After.IsActive);
        Assert.Same(update.Before, update.After);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, ArchivePath));
    }

    private static void SetArchived(JsonObject link, int version)
    {
        link["is_active"] = false;
        link["version"] = version;
    }
}
