using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.ApiKeys;

public sealed class CredentialKeyTests
{
    private static readonly Uri Server = new(CliHarness.Server);

    [Fact]
    public void The_prefix_of_a_stored_key_is_the_one_in_use()
    {
        ResolvedProfile profile = new("default", Server, CliHarness.ApiKey, "keyring", null);

        Assert.Equal(CliHarness.KeyPrefix, CredentialKey.PrefixInUse(profile));
    }

    [Fact]
    public void The_prefix_of_a_key_from_the_environment_is_the_one_in_use()
    {
        ResolvedProfile profile = new("default", Server, CliHarness.OtherApiKey, ResolvedProfile.EnvironmentSource, null);

        Assert.Equal(CliHarness.OtherKeyPrefix, CredentialKey.PrefixInUse(profile));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ1In0.c2ln")]
    [InlineData("kyberware_AbCd123_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg")]
    public void A_missing_credential_or_one_that_is_not_an_api_key_has_no_prefix(string? credential)
    {
        ResolvedProfile profile = new("default", Server, credential, credential is null ? ResolvedProfile.NoCredential : "keyring", null);

        Assert.Null(CredentialKey.PrefixInUse(profile));
    }

    [Fact]
    public async Task The_prefix_comes_from_the_profile_a_command_resolves()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        CliContext context = cli.CreateContext();

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);

        Assert.Equal(CliHarness.KeyPrefix, CredentialKey.PrefixInUse(profile));
    }
}
