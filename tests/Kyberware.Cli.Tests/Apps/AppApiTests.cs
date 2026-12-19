using Kyberware.Cli.Apps;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Apps;

public sealed class AppApiTests
{
    private static readonly Guid AppId = Guid.Parse(WorkspaceFixtures.IosAppId);

    private static readonly Guid KeyId = Guid.Parse(WorkspaceFixtures.SdkKeyId);

    [Fact]
    public void The_paths_are_those_of_the_app_endpoints()
    {
        Assert.Equal("/api/v1/apps", AppApi.Apps);
        Assert.Equal(WorkspaceFixtures.AppPath(), AppApi.App(AppId));
        Assert.Equal(WorkspaceFixtures.SdkKeysPath(), AppApi.SdkKeys(AppId));
        Assert.Equal(WorkspaceFixtures.SdkKeyPath(), AppApi.SdkKey(AppId, KeyId));
    }
}
