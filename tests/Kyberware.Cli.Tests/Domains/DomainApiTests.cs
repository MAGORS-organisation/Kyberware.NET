using Kyberware.Cli.Domains;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DomainApiTests
{
    private static readonly Guid Id = Guid.Parse(LinkFixtures.DomainId);

    [Fact]
    public void The_paths_name_the_domain_by_its_id()
    {
        Assert.Equal("/api/v1/domains", DomainApi.Domains);
        Assert.Equal("/api/v1/domains/" + LinkFixtures.DomainId, DomainApi.Domain(Id));
        Assert.Equal("/api/v1/domains/" + LinkFixtures.DomainId + "/verify-ownership", DomainApi.VerifyOwnership(Id));
        Assert.Equal("/api/v1/domains/" + LinkFixtures.DomainId + "/verify", DomainApi.Verify(Id));
        Assert.Equal("/api/v1/domains/" + LinkFixtures.DomainId + "/verifications", DomainApi.Verifications(Id));
    }

    [Fact]
    public void The_link_paths_are_the_same_paths()
    {
        Guid app = Guid.Parse(LinkFixtures.AppId);

        Assert.Equal(DomainApi.Domains, LinkApi.Domains);
        Assert.Equal("/api/v1/apps", LinkApi.Apps);
        Assert.Equal("/api/v1/apps/" + LinkFixtures.AppId, LinkApi.App(app));
    }
}
