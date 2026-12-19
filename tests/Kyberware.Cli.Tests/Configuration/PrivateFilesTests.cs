using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Tests.Configuration;

public sealed class PrivateFilesTests
{
    [Fact]
    public async Task On_Windows_a_written_file_is_private_whatever_its_directory_hands_down()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string directory = Path.Combine(scratch.FullPath, "shared");
        Directory.CreateDirectory(directory);

        // What another user who can still change the directory's list could slip in just before the
        // file is created.
        GrantEveryoneInheritableRead(directory);
        string file = Path.Combine(directory, "default");

        await PrivateFiles.WriteAtomicAsync(file, "not a real secret"u8.ToArray(), TestContext.Current.CancellationToken);

        FileSecurity security = new FileInfo(file).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "The file takes entries from its directory.");
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(CurrentUser(), rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal("not a real secret", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void On_Windows_a_directory_made_private_belongs_to_the_current_user()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string directory = Path.Combine(scratch.FullPath, "credentials");
        Directory.CreateDirectory(directory);
        GrantEveryoneInheritableRead(directory);

        PrivateFiles.CreateDirectory(directory, restrictExisting: true);

        DirectorySecurity security = new DirectoryInfo(directory).GetAccessControl();
        Assert.Equal(CurrentUser(), security.GetOwner(typeof(SecurityIdentifier)));
        Assert.True(security.AreAccessRulesProtected);
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(CurrentUser(), rule.IdentityReference);
    }

    [SupportedOSPlatform("windows")]
    private static void GrantEveryoneInheritableRead(string directory)
    {
        DirectoryInfo info = new(directory);
        DirectorySecurity security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Read,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User!;
    }
}
