using System.Runtime.Versioning;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials;

/// <summary>The Secret Service store against a stand-in <c>secret-tool</c> script; Linux only.</summary>
public sealed class SecretToolStoreTests
{
    private const string Secret = "kyberware_AbCd1234_SecretToolTestOnlyNotARealSecret0000000000";

    [Fact]
    public async Task Save_passes_the_secret_on_standard_input_and_never_as_an_argument()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("secret-tool runs on Linux only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string argumentsFile = Path.Combine(scratch.FullPath, "args.txt");
        string inputFile = Path.Combine(scratch.FullPath, "stdin.txt");
        string script = Path.Combine(scratch.FullPath, "secret-tool");
        await File.WriteAllTextAsync(
            script,
            "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + argumentsFile + "'\ncat > '" + inputFile + "'\n",
            TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        SecretToolStore store = new(script);
        await store.SaveAsync("default", Secret, TestContext.Current.CancellationToken);

        SecretAssert.Same(Secret, await File.ReadAllTextAsync(inputFile, TestContext.Current.CancellationToken));
        string[] arguments = await File.ReadAllLinesAsync(argumentsFile, TestContext.Current.CancellationToken);
        Assert.False(
            arguments.Any(argument => argument.Contains("SecretToolTestOnly", StringComparison.Ordinal)),
            "The secret was passed as a process argument.");
        Assert.Equal("store", arguments[0]);
        Assert.Contains("default", arguments);
    }

    [Fact]
    public async Task An_entry_with_a_suffix_is_the_profile_attribute_and_2048_characters_pass_on_standard_input()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("secret-tool runs on Linux only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string argumentsFile = Path.Combine(scratch.FullPath, "args.txt");
        string inputFile = Path.Combine(scratch.FullPath, "stdin.txt");
        string script = Path.Combine(scratch.FullPath, "secret-tool");
        await File.WriteAllTextAsync(
            script,
            "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + argumentsFile + "'\ncat > '" + inputFile + "'\n",
            TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string longest = new('t', 2048);

        SecretToolStore store = new(script);
        await store.SaveAsync("default.oidc-1", longest, TestContext.Current.CancellationToken);

        SecretAssert.Same(longest, await File.ReadAllTextAsync(inputFile, TestContext.Current.CancellationToken));
        string[] arguments = await File.ReadAllLinesAsync(argumentsFile, TestContext.Current.CancellationToken);
        Assert.Equal(["store", "--label=Kyberware CLI (default.oidc-1)", "service", "Kyberware", "profile", "default.oidc-1"], arguments);
    }

    [Fact]
    public async Task A_credential_of_2049_characters_or_an_invalid_entry_is_refused_before_secret_tool_runs()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("secret-tool runs on Linux only.");
            return;
        }

        using ScratchDirectory scratch = new();
        string marker = Path.Combine(scratch.FullPath, "ran.txt");
        string script = Path.Combine(scratch.FullPath, "secret-tool");
        await File.WriteAllTextAsync(script, "#!/bin/sh\ntouch '" + marker + "'\ncat > /dev/null\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        SecretToolStore store = new(script);

        CliException tooLong = await SaveRefusedAsync(store, "default.oidc-1", new string('t', 2049));
        CliException badEntry = await SaveRefusedAsync(store, "default.oidc.1", Secret);

        Assert.Equal(ExitCodes.Usage, tooLong.ExitCode);
        Assert.Equal(ExitCodes.Usage, badEntry.ExitCode);
        Assert.False(File.Exists(marker));
    }

    /// <summary>Saves a credential that the store has to refuse, and returns the refusal.</summary>
    /// <param name="store">The store.</param>
    /// <param name="entry">The entry name.</param>
    /// <param name="credential">The credential.</param>
    /// <returns>The refusal.</returns>
    [SupportedOSPlatform("linux")]
    private static Task<CliException> SaveRefusedAsync(SecretToolStore store, string entry, string credential) =>
        Assert.ThrowsAsync<CliException>(() => store.SaveAsync(entry, credential, TestContext.Current.CancellationToken));
}
