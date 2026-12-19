using System.Runtime.InteropServices;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class CliEnvironmentTests
{
    private static readonly string s_home = Path.Combine(Path.GetTempPath(), "kyberware-home");

    [Fact]
    public void Get_returns_the_value_of_a_set_variable()
    {
        CliEnvironment environment = Create(OSPlatform.Linux, new() { ["KYBERWARE_PROFILE"] = "staging" });

        Assert.Equal("staging", environment.Get(CliEnvironment.ProfileVariable));
    }

    [Fact]
    public void Get_treats_missing_and_empty_variables_as_null()
    {
        CliEnvironment environment = Create(OSPlatform.Linux, new() { ["KYBERWARE_SERVER"] = "" });

        Assert.Null(environment.Get(CliEnvironment.ServerVariable));
        Assert.Null(environment.Get(CliEnvironment.ApiKeyVariable));
    }

    [Fact]
    public void Config_directory_comes_from_KYBERWARE_CONFIG_DIR_when_set()
    {
        string explicitDirectory = Path.Combine(Path.GetTempPath(), "kyberware-explicit");
        CliEnvironment environment = Create(OSPlatform.Windows, new()
        {
            ["KYBERWARE_CONFIG_DIR"] = explicitDirectory,
            ["APPDATA"] = Path.Combine(s_home, "Roaming"),
        });

        Assert.Equal(Path.GetFullPath(explicitDirectory), environment.ConfigDirectory);
    }

    [Fact]
    public void Config_directory_on_Windows_is_under_APPDATA()
    {
        string appData = Path.Combine(s_home, "AppData", "Roaming");
        CliEnvironment environment = Create(OSPlatform.Windows, new() { ["APPDATA"] = appData });

        Assert.Equal(Path.Combine(appData, "Kyberware"), environment.ConfigDirectory);
    }

    [Fact]
    public void Config_directory_on_macOS_is_under_Application_Support()
    {
        CliEnvironment environment = Create(OSPlatform.OSX, new());

        Assert.Equal(Path.Combine(s_home, "Library", "Application Support", "Kyberware"), environment.ConfigDirectory);
    }

    [Fact]
    public void Config_directory_on_Linux_follows_XDG_CONFIG_HOME()
    {
        string xdg = Path.Combine(Path.GetTempPath(), "kyberware-xdg");
        CliEnvironment environment = Create(OSPlatform.Linux, new() { ["XDG_CONFIG_HOME"] = xdg });

        Assert.Equal(Path.Combine(xdg, "kyberware"), environment.ConfigDirectory);
    }

    [Fact]
    public void Config_directory_on_Linux_defaults_to_dot_config()
    {
        CliEnvironment environment = Create(OSPlatform.Linux, new());

        Assert.Equal(Path.Combine(s_home, ".config", "kyberware"), environment.ConfigDirectory);
    }

    [Fact]
    public void Config_directory_on_Linux_ignores_a_relative_XDG_CONFIG_HOME()
    {
        CliEnvironment environment = Create(OSPlatform.Linux, new() { ["XDG_CONFIG_HOME"] = "relative/config" });

        Assert.Equal(Path.Combine(s_home, ".config", "kyberware"), environment.ConfigDirectory);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void Interactive_only_when_input_and_output_are_terminals(bool inputRedirected, bool outputRedirected, bool expected)
    {
        CliEnvironment environment = new(
            new Dictionary<string, string?>(),
            OSPlatform.Linux,
            inputRedirected,
            outputRedirected,
            isErrorRedirected: false,
            s_home);

        Assert.Equal(expected, environment.IsInteractive);
    }

    [Fact]
    public void Clock_defaults_to_the_system_clock()
    {
        CliEnvironment environment = Create(OSPlatform.Linux, new());

        Assert.Same(TimeProvider.System, environment.Clock);
    }

    [Fact]
    public void FromProcess_reflects_the_running_process()
    {
        CliEnvironment environment = CliEnvironment.FromProcess();

        Assert.True(RuntimeInformation.IsOSPlatform(environment.Platform));
        Assert.False(string.IsNullOrEmpty(environment.ConfigDirectory));
        Assert.True(Path.IsPathRooted(environment.ConfigDirectory));
    }

    private static CliEnvironment Create(OSPlatform platform, Dictionary<string, string?> variables) =>
        new(variables, platform, isInputRedirected: true, isOutputRedirected: true, isErrorRedirected: true, s_home);
}
