using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class FileCredentialStoreTests
{
    private const string Secret = "kyberware_AbCd1234_test-only-not-a-real-secret-0000000000000000";

    [Fact]
    public async Task Save_read_and_delete_round_trip()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        SecretAssert.Same(Secret, await store.ReadAsync("default", TestContext.Current.CancellationToken));

        Assert.True(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("default", TestContext.Current.CancellationToken));
        Assert.False(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Each_profile_has_its_own_file_named_after_it()
    {
        using ScratchDirectory scratch = new();
        string directory = Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName);
        FileCredentialStore store = new(directory);

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await store.SaveAsync("staging", Secret + "-staging", TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(directory, "default"), store.PathFor("default"));
        Assert.True(File.Exists(Path.Combine(directory, "default")));
        Assert.True(File.Exists(Path.Combine(directory, "staging")));
        SecretAssert.Same(Secret + "-staging", await store.ReadAsync("staging", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_entry_with_a_suffix_has_its_own_file_beside_the_profile()
    {
        using ScratchDirectory scratch = new();
        string directory = Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName);
        FileCredentialStore store = new(directory);

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await store.SaveAsync("default.oidc", Secret + "-session", TestContext.Current.CancellationToken);
        await store.SaveAsync("default.oidc-1", Secret + "-chunk", TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(directory, "default.oidc"), store.PathFor("default.oidc"));
        Assert.True(File.Exists(Path.Combine(directory, "default.oidc")));
        Assert.True(File.Exists(Path.Combine(directory, "default.oidc-1")));
        SecretAssert.Same(Secret, await store.ReadAsync("default", TestContext.Current.CancellationToken));
        SecretAssert.Same(Secret + "-session", await store.ReadAsync("default.oidc", TestContext.Current.CancellationToken));
        Assert.True(await store.DeleteAsync("default.oidc", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("default.oidc", TestContext.Current.CancellationToken));
        SecretAssert.Same(Secret + "-chunk", await store.ReadAsync("default.oidc-1", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(".oidc")]
    [InlineData("default.")]
    [InlineData("default.oidc/../x")]
    [InlineData("default.OIDC")]
    public async Task An_invalid_entry_is_a_usage_error(string entry)
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync(entry, Secret, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.False(Directory.Exists(store.DirectoryPath));
    }

    [Fact]
    public async Task A_credential_of_2048_characters_is_stored_and_one_more_is_refused()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));
        string longest = new('t', 2048);

        await store.SaveAsync("default.oidc-1", longest, TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync("default.oidc-2", longest + "t", TestContext.Current.CancellationToken));

        SecretAssert.Same(longest, await store.ReadAsync("default.oidc-1", TestContext.Current.CancellationToken));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Null(await store.ReadAsync("default.oidc-2", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Save_replaces_an_earlier_credential()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await store.SaveAsync("default", Secret + "-rotated", TestContext.Current.CancellationToken);

        SecretAssert.Same(Secret + "-rotated", await store.ReadAsync("default", TestContext.Current.CancellationToken));
        string file = Assert.Single(Directory.GetFiles(store.DirectoryPath));
        Assert.Equal("default", Path.GetFileName(file));
    }

    [Fact]
    public async Task Read_of_a_missing_directory_or_file_is_null()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        Assert.Null(await store.ReadAsync("default", TestContext.Current.CancellationToken));
        Assert.False(await store.DeleteAsync("default", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Read_tolerates_a_trailing_line_break_added_by_hand()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));
        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(store.PathFor("default"), "\r\n", TestContext.Current.CancellationToken);

        SecretAssert.Same(Secret, await store.ReadAsync("default", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("Default")]
    [InlineData("")]
    public async Task An_invalid_profile_name_is_a_usage_error(string profile)
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync(profile, Secret, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.False(Directory.Exists(store.DirectoryPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("line\nbreak")]
    public async Task An_unusable_credential_is_refused_without_repeating_it(string secret)
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => store.SaveAsync("default", secret, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        if (secret.Trim().Length > 0)
        {
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task On_Unix_the_file_is_0600_and_the_directory_0700()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.PathFor("default")));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(store.DirectoryPath));
        }
    }

    [Fact]
    public async Task On_Unix_an_existing_directory_is_tightened_to_0700()
    {
        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.ConfigDirectory, FileCredentialStore.DirectoryName));

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode Open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            Directory.CreateDirectory(store.DirectoryPath, Open);
            File.SetUnixFileMode(store.DirectoryPath, Open);

            await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(store.DirectoryPath));
        }
    }


    [Fact]
    public async Task On_Windows_the_directory_and_the_file_are_private_to_the_current_user()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        using ScratchDirectory scratch = new();
        ICredentialStore store = CredentialStoreFactory.Create(scratch.CreateEnvironment(), CredentialStoreFactory.FileKind);
        FileCredentialStore file = Assert.IsType<FileCredentialStore>(store);

        await file.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        AssertOwnerOnly(file.DirectoryPath, file.PathFor("default"));
    }

    [Fact]
    public async Task On_Windows_an_existing_directory_that_inherits_access_is_made_private()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access control lists only.");
            return;
        }

        using ScratchDirectory scratch = new();
        FileCredentialStore store = new(Path.Combine(scratch.FullPath, "shared", FileCredentialStore.DirectoryName));
        Directory.CreateDirectory(store.DirectoryPath);
        await File.WriteAllTextAsync(Path.Combine(store.DirectoryPath, "staging"), Secret, TestContext.Current.CancellationToken);
        Assert.False(new DirectoryInfo(store.DirectoryPath).GetAccessControl().AreAccessRulesProtected);

        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        AssertOwnerOnly(store.DirectoryPath, store.PathFor("default"));
        AssertOwnerOnly(store.DirectoryPath, store.PathFor("staging"));
    }

    [Fact]
    public void Name_and_fallback_flag()
    {
        FileCredentialStore store = new(Path.Combine(Path.GetTempPath(), "kyberware-unused"), isFallback: true);

        Assert.Equal("credentials file", store.Name);
        Assert.True(store.IsFallback);
        Assert.False(new FileCredentialStore(store.DirectoryPath).IsFallback);
    }

    [SupportedOSPlatform("windows")]
    private static void AssertOwnerOnly(string directoryPath, string filePath)
    {
        SecurityIdentifier user;
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
        {
            user = identity.User!;
        }

        DirectorySecurity directory = new DirectoryInfo(directoryPath).GetAccessControl();
        Assert.True(directory.AreAccessRulesProtected, "The directory still inherits access from its parent.");
        FileSystemAccessRule directoryRule = Assert.Single(
            directory.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(user, directoryRule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, directoryRule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, directoryRule.FileSystemRights);

        FileSecurity file = new FileInfo(filePath).GetAccessControl();
        FileSystemAccessRule fileRule = Assert.Single(
            file.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(user, fileRule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, fileRule.AccessControlType);
    }
}
