using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class PrivateTempDirectoryTests : IDisposable
{
    private readonly ScratchDirectory _scratch = new();
    private readonly List<string> _systemDirectories = [];

    [Fact]
    public void Every_directory_under_the_system_temp_is_new_and_carries_the_prefix()
    {
        string first = CreateUnderSystemTemp();
        string second = CreateUnderSystemTemp();

        Assert.NotEqual(first, second);
        Assert.True(Directory.Exists(first));
        Assert.True(Directory.Exists(second));
        Assert.StartsWith("kyberware-test-", Path.GetFileName(first), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(first));
    }

    [Fact]
    public void On_Unix_the_directory_is_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        string directory = CreateUnderSystemTemp();

        Assert.Equal(PrivateFiles.OwnerDirectoryMode, File.GetUnixFileMode(directory));
    }

    [Fact]
    public void On_Windows_the_directory_has_an_owner_only_access_list()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        string directory = CreateUnderSystemTemp();

        DirectorySecurity security = new DirectoryInfo(directory).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(CurrentUser(), rule.IdentityReference);
    }

    [Fact]
    public async Task Files_are_written_with_lf_line_ends_without_a_byte_order_mark_and_replaced()
    {
        using PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-");

        string path = await directory.WriteFileAsync("rules-7319422148110589953.yaml", "a\r\nb\rc\n", TestContext.Current.CancellationToken);
        Assert.Equal(Path.Combine(directory.Path, "rules-7319422148110589953.yaml"), path);
        Assert.Equal("a\nb\nc\n"u8.ToArray(), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));

        await directory.WriteFileAsync("rules-7319422148110589953.yaml", "ľ\n", TestContext.Current.CancellationToken);
        Assert.Equal("ľ\n"u8.ToArray(), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task On_Unix_files_are_for_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        using PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-");
        string path = await directory.WriteFileAsync("rules.yaml", "rules: []\n", TestContext.Current.CancellationToken);

        Assert.Equal(PrivateFiles.OwnerFileMode, File.GetUnixFileMode(path));
    }

    [Fact]
    public async Task On_Windows_files_have_an_owner_only_access_list()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        using PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-");
        string path = await directory.WriteFileAsync("rules.yaml", "rules: []\n", TestContext.Current.CancellationToken);

        FileSecurity security = new FileInfo(path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(CurrentUser(), rule.IdentityReference);
    }

    [Theory]
    [InlineData("../rules.yaml")]
    [InlineData("sub/rules.yaml")]
    [InlineData("..")]
    [InlineData(" ")]
    public async Task Only_plain_file_names_are_written(string name)
    {
        using PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => directory.WriteFileAsync(name, "x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_directory_that_cannot_be_created_is_a_usage_error()
    {
        IOException cause = new("No space left on device.");

        CliException error = Assert.Throws<CliException>(() => PrivateTempDirectory.Create(_ => throw cause, "kyberware-edit-"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Cannot create a private temporary directory: No space left on device.", error.Message);
        Assert.Equal("Point TMPDIR, or TEMP on Windows, at a directory you can write to.", error.Hint);
        Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_is_a_usage_error_that_names_it()
    {
        using PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-");
        Directory.Delete(directory.Path);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => directory.WriteFileAsync("rules.yaml", "rules: []\n", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.StartsWith("Cannot write " + Path.Combine(directory.Path, "rules.yaml") + ": ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(".", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispose_deletes_the_directory_unless_it_is_kept()
    {
        string deleted;
        using (PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-"))
        {
            deleted = directory.Path;
            await directory.WriteFileAsync("rules.yaml", "rules: []\n", TestContext.Current.CancellationToken);
        }

        string kept;
        using (PrivateTempDirectory directory = PrivateTempDirectory.Create(CreateInScratch, "kyberware-edit-"))
        {
            kept = directory.Path;
            await directory.WriteFileAsync("rules.yaml", "rules: []\n", TestContext.Current.CancellationToken);
            directory.Keep();
        }

        Assert.False(Directory.Exists(deleted));
        Assert.True(File.Exists(Path.Combine(kept, "rules.yaml")));
    }

    public void Dispose()
    {
        foreach (string directory in _systemDirectories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temporary directory does not affect other tests.
            }
            catch (UnauthorizedAccessException)
            {
                // As above.
            }
        }

        _scratch.Dispose();
    }

    private string CreateUnderSystemTemp()
    {
        string directory = PrivateTempDirectory.CreateUnderSystemTemp("kyberware-test-");
        _systemDirectories.Add(directory);
        return directory;
    }

    private string CreateInScratch(string prefix)
    {
        string path = Path.Combine(_scratch.FullPath, prefix + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return path;
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User!;
    }
}
