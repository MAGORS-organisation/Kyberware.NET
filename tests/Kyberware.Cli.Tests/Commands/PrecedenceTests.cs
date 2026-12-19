using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Credentials;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// Flags win over environment variables, which win over <c>config.json</c>: for the profile, the
/// server and the credential.
/// </summary>
public sealed class PrecedenceTests
{
    [Fact]
    public async Task The_profile_comes_from_the_flag_then_KYBERWARE_PROFILE_then_the_current_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        await cli.SeedProfileAsync("staging", "https://staging.example.test", current: false);
        await cli.SeedProfileAsync("ci", "https://ci.example.test", current: false);
        cli.AnswerTenant();
        cli.AnswerKeys("owner");

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Equal(ProfileNames.Default, cli.DetailValue("Profile"));
        Assert.Equal(CliHarness.Server, cli.DetailValue("Server"));

        cli.ClearOutput();
        cli.Variables[CliEnvironment.ProfileVariable] = "staging";
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Equal("staging", cli.DetailValue("Profile"));
        Assert.Equal("https://staging.example.test", cli.DetailValue("Server"));

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami", "--profile", "ci"));
        Assert.Equal("ci", cli.DetailValue("Profile"));
        Assert.Equal("https://ci.example.test", cli.DetailValue("Server"));

        Assert.Equal(
            new[] { "go.example.test", "staging.example.test", "ci.example.test" },
            cli.Requests.Select(request => request.Uri.Host).Distinct());
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_server_comes_from_the_flag_then_KYBERWARE_SERVER_then_the_profile()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default, withKey: false);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.ApiKey;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Equal(CliHarness.Server, cli.DetailValue("Server"));

        cli.ClearOutput();
        cli.Variables[CliEnvironment.ServerVariable] = "https://env.example.test";
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Equal("https://env.example.test", cli.DetailValue("Server"));

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami", "--server", "https://flag.example.test"));
        Assert.Equal("https://flag.example.test", cli.DetailValue("Server"));

        Assert.Equal(
            new[] { "go.example.test", "env.example.test", "flag.example.test" },
            cli.Requests.Select(request => request.Uri.Host).Distinct());
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task KYBERWARE_API_KEY_wins_over_the_stored_key_and_is_not_stored()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync(ProfileNames.Default);
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;
        cli.AnswerTenant();
        cli.AnswerKeys("owner");

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));

        Assert.Equal(CliEnvironment.ApiKeyVariable, cli.DetailValue("Credential"));
        Assert.Equal(CliHarness.OtherKeyPrefix, cli.DetailValue("Key prefix"));
        Assert.True(cli.AnyRequestCarried(CliHarness.OtherApiKey), "The key from KYBERWARE_API_KEY was not sent.");
        Assert.False(cli.AnyRequestCarried(CliHarness.ApiKey), "The stored key was sent although KYBERWARE_API_KEY is set.");
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
        Assert.Equal(1, cli.Store.Count);
        cli.AssertNoSecretLeaked();
    }
}
