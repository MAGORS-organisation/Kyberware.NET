using System.Globalization;
using System.Net;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class WorkspaceSlugsTests
{
    [Fact]
    public async Task One_read_with_the_deleted_workspaces_gives_the_slugs()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerWorkspaces(cli);
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");

        IReadOnlyDictionary<Guid, string>? slugs = await WorkspaceSlugs.TryReadAsync(context, api, TestContext.Current.CancellationToken);

        Assert.NotNull(slugs);
        Assert.Equal("acme", slugs[Guid.Parse(AbuseFixtures.AcmeId)]);
        Assert.Equal("default", slugs[Guid.Parse(AbuseFixtures.DefaultWorkspaceId)]);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(AbuseFixtures.TenantsPath, request.Uri.AbsolutePath);
        Assert.Equal("?include_deleted=true&limit=200", request.Uri.Query);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_failed_read_gives_no_slugs_and_says_so_with_verbose(HttpStatusCode status)
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(status));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status", "--verbose");

        IReadOnlyDictionary<Guid, string>? slugs = await WorkspaceSlugs.TryReadAsync(context, api, TestContext.Current.CancellationToken);

        Assert.Null(slugs);
        Assert.Contains(
            "Could not read the workspace list (HTTP " + ((int)status).ToString(CultureInfo.InvariantCulture)
                + "), so workspaces are shown by their short ids.",
            cli.StderrLines);
    }

    [Fact]
    public async Task Without_verbose_a_failed_read_writes_nothing()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");

        Assert.Null(await WorkspaceSlugs.TryReadAsync(context, api, TestContext.Current.CancellationToken));
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task A_401_ends_the_command()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.TenantsPath, _ => AbuseFixtures.Status(HttpStatusCode.Unauthorized));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => WorkspaceSlugs.TryReadAsync(context, api, TestContext.Current.CancellationToken));

        Assert.Equal(401, error.StatusCode);
    }
}
