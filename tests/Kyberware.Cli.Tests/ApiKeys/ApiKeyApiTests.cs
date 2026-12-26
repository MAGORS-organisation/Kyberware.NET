using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.ApiKeys;

public sealed class ApiKeyApiTests
{
    [Fact]
    public void The_paths_are_those_of_the_api_key_endpoints()
    {
        Assert.Equal("/api/v1/api-keys", ApiKeyApi.ApiKeys);
        Assert.Equal(AuthCommands.ApiKeysPath, ApiKeyApi.ApiKeys);
        Assert.Equal(
            WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.NewKeyId),
            ApiKeyApi.ApiKey(Guid.Parse(WorkspaceFixtures.NewKeyId.ToUpperInvariant())));
        Assert.Equal("include_revoked", ApiKeyApi.IncludeRevoked);
    }
}
