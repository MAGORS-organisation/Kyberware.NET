using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Configuration;

namespace Kyberware.Cli.Tests.Credentials;

/// <summary>The Secret Service detection, which runs on every platform although the store runs on Linux only.</summary>
public sealed class SecretToolLocatorTests
{
    [Fact]
    public void A_session_bus_address_and_the_program_on_PATH_find_the_program()
    {
        using ScratchDirectory scratch = new();
        string bin = CreateBin(scratch);

        string? found = SecretToolLocator.Find(scratch.CreateEnvironment(variables: new()
        {
            ["PATH"] = Path.Combine(scratch.FullPath, "empty") + Path.PathSeparator + bin,
            [SecretToolLocator.SessionBusVariable] = "unix:path=/run/user/1000/bus",
        }));

        Assert.Equal(Path.Combine(bin, SecretToolLocator.ProgramName), found);
    }

    [Fact]
    public void The_systemd_user_bus_in_the_runtime_directory_counts_as_a_session_bus()
    {
        using ScratchDirectory scratch = new();
        string bin = CreateBin(scratch);
        string runtime = Path.Combine(scratch.FullPath, "runtime");
        Directory.CreateDirectory(runtime);
        File.WriteAllText(Path.Combine(runtime, "bus"), string.Empty);

        CliEnvironment environment = scratch.CreateEnvironment(variables: new()
        {
            ["PATH"] = bin,
            [SecretToolLocator.RuntimeDirectoryVariable] = runtime,
        });

        Assert.True(SecretToolLocator.HasSessionBus(environment));
        Assert.Equal(Path.Combine(bin, SecretToolLocator.ProgramName), SecretToolLocator.Find(environment));
    }

    [Fact]
    public void Without_a_session_bus_nothing_is_found()
    {
        using ScratchDirectory scratch = new();
        string bin = CreateBin(scratch);
        string runtime = Path.Combine(scratch.FullPath, "runtime-without-bus");
        Directory.CreateDirectory(runtime);

        CliEnvironment environment = scratch.CreateEnvironment(variables: new()
        {
            ["PATH"] = bin,
            [SecretToolLocator.RuntimeDirectoryVariable] = runtime,
        });

        Assert.False(SecretToolLocator.HasSessionBus(environment));
        Assert.Null(SecretToolLocator.Find(environment));
    }

    [Fact]
    public void Without_the_program_on_PATH_nothing_is_found()
    {
        using ScratchDirectory scratch = new();
        string empty = Path.Combine(scratch.FullPath, "empty");
        Directory.CreateDirectory(empty);

        Assert.Null(SecretToolLocator.Find(scratch.CreateEnvironment(variables: new()
        {
            ["PATH"] = empty,
            [SecretToolLocator.SessionBusVariable] = "unix:path=/run/user/1000/bus",
        })));
        Assert.Null(SecretToolLocator.Find(scratch.CreateEnvironment(variables: new()
        {
            [SecretToolLocator.SessionBusVariable] = "unix:path=/run/user/1000/bus",
        })));
    }

    [Fact]
    public void A_relative_PATH_entry_is_skipped_even_when_it_holds_the_program()
    {
        using ScratchDirectory scratch = new();
        string bin = CreateBin(scratch);
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, bin);
        if (Path.IsPathRooted(relative))
        {
            Assert.Skip("The scratch directory is on another drive than the current directory.");
            return;
        }

        // The entry does lead to the program from the current directory, so only the rule skips it.
        Assert.True(File.Exists(Path.Combine(relative, SecretToolLocator.ProgramName)));

        string? found = SecretToolLocator.Find(scratch.CreateEnvironment(variables: new()
        {
            ["PATH"] = relative,
            [SecretToolLocator.SessionBusVariable] = "unix:path=/run/user/1000/bus",
        }));

        Assert.Null(found);
    }

    /// <summary>Creates a directory with an empty <c>secret-tool</c> file in it.</summary>
    private static string CreateBin(ScratchDirectory scratch)
    {
        string bin = Path.Combine(scratch.FullPath, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, SecretToolLocator.ProgramName), string.Empty);
        return bin;
    }
}
