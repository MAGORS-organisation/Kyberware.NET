using System.Runtime.InteropServices;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class CredentialStoreFactoryTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("FILE")]
    public void File_kind_gives_the_file_store_in_the_config_directory(string kind)
    {
        using ScratchDirectory scratch = new();
        CliEnvironment environment = scratch.CreateEnvironment();

        ICredentialStore store = CredentialStoreFactory.Create(environment, kind);

        FileCredentialStore file = Assert.IsType<FileCredentialStore>(store);
        Assert.False(file.IsFallback);
        Assert.Equal(Path.Combine(environment.ConfigDirectory, "credentials"), file.DirectoryPath);
    }

    [Fact]
    public void Keyring_on_a_platform_without_a_keyring_falls_back_to_the_file_store()
    {
        using ScratchDirectory scratch = new();
        CliEnvironment environment = scratch.CreateEnvironment(OSPlatform.Create("PLAN9"));

        ICredentialStore store = CredentialStoreFactory.Create(environment, CredentialStoreFactory.KeyringKind);

        FileCredentialStore file = Assert.IsType<FileCredentialStore>(store);
        Assert.True(file.IsFallback);
        Assert.Equal(Path.Combine(environment.ConfigDirectory, "credentials"), file.DirectoryPath);
    }

    [Fact]
    public void Keyring_on_Linux_without_secret_tool_falls_back_to_the_file_store()
    {
        // Off Linux the factory never looks for secret-tool, so the test would pass for the wrong reason.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux keyring detection runs on Linux only.");
        using ScratchDirectory scratch = new();
        string emptyBin = Path.Combine(scratch.FullPath, "bin");
        Directory.CreateDirectory(emptyBin);
        CliEnvironment environment = scratch.CreateEnvironment(
            OSPlatform.Linux,
            new Dictionary<string, string?>
            {
                ["PATH"] = emptyBin,
                ["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=/run/user/1000/bus",
            });

        ICredentialStore store = CredentialStoreFactory.Create(environment, "keyring");

        Assert.True(Assert.IsType<FileCredentialStore>(store).IsFallback);
    }

    [Fact]
    public void Keyring_on_Linux_without_a_session_bus_falls_back_to_the_file_store()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux keyring detection runs on Linux only.");
        using ScratchDirectory scratch = new();
        string bin = Path.Combine(scratch.FullPath, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "secret-tool"), "#!/bin/sh\n");
        CliEnvironment environment = scratch.CreateEnvironment(
            OSPlatform.Linux,
            new Dictionary<string, string?> { ["PATH"] = bin });

        ICredentialStore store = CredentialStoreFactory.Create(environment, "keyring");

        Assert.True(Assert.IsType<FileCredentialStore>(store).IsFallback);
    }

    [Fact]
    public void Keyring_on_Linux_with_a_session_bus_and_secret_tool_gives_the_Secret_Service_store()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Linux keyring detection runs on Linux only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string bin = Path.Combine(scratch.FullPath, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "secret-tool"), "#!/bin/sh\n");
        CliEnvironment environment = scratch.CreateEnvironment(
            OSPlatform.Linux,
            new Dictionary<string, string?>
            {
                ["PATH"] = bin,
                ["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=/run/user/1000/bus",
            });

        ICredentialStore store = CredentialStoreFactory.Create(environment, "keyring");

        Assert.IsType<SecretToolStore>(store);
    }

    [Fact]
    public void An_unknown_kind_names_the_login_option_that_sets_it_again()
    {
        using ScratchDirectory scratch = new();

        CliException error = Assert.Throws<CliException>(
            () => CredentialStoreFactory.Create(scratch.CreateEnvironment(), "vault"));

        Assert.Contains("kyberware login --credential-store keyring", error.Hint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vault")]
    [InlineData("")]
    public void An_unknown_kind_is_a_usage_error(string kind)
    {
        using ScratchDirectory scratch = new();

        CliException error = Assert.Throws<CliException>(
            () => CredentialStoreFactory.Create(scratch.CreateEnvironment(), kind));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Fact]
    public void Keyring_on_this_computer_gives_a_usable_store()
    {
        using ScratchDirectory scratch = new();
        CliEnvironment real = CliEnvironment.FromProcess();
        CliEnvironment environment = new(
            new Dictionary<string, string?>
            {
                [CliEnvironment.ConfigDirectoryVariable] = scratch.ConfigDirectory,
                ["PATH"] = real.Get("PATH"),
                ["DBUS_SESSION_BUS_ADDRESS"] = real.Get("DBUS_SESSION_BUS_ADDRESS"),
                ["XDG_RUNTIME_DIR"] = real.Get("XDG_RUNTIME_DIR"),
            },
            real.Platform,
            isInputRedirected: true,
            isOutputRedirected: true,
            isErrorRedirected: true,
            scratch.FullPath);

        ICredentialStore store = CredentialStoreFactory.Create(environment, "keyring");

        Assert.False(string.IsNullOrWhiteSpace(store.Name));
        if (OperatingSystem.IsWindows())
        {
            // The Credential Manager is there unless the session has no credential set.
            Assert.True(store is WindowsCredentialStore or FileCredentialStore { IsFallback: true });
        }
    }
}
