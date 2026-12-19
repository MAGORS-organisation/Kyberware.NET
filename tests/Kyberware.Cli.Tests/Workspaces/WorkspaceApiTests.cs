using Kyberware.Cli.Commands;
using Kyberware.Cli.Workspaces;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class WorkspaceApiTests
{
    [Fact]
    public void The_paths_are_those_of_the_tenant_endpoints()
    {
        Assert.Equal("/api/v1/tenants", WorkspaceApi.Tenants);
        Assert.Equal("/api/v1/tenants/me", WorkspaceApi.Own);
        Assert.Equal(AuthCommands.TenantPath, WorkspaceApi.Own);
        Assert.Equal(
            "/api/v1/tenants/0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90",
            WorkspaceApi.Tenant(Guid.Parse("0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90")));
    }

    [Fact]
    public void The_list_query_and_cap_are_the_server_s()
    {
        Assert.Equal("includeDeleted", WorkspaceApi.IncludeDeleted);
        Assert.Equal(500, WorkspaceApi.ListLimit);
    }
}
