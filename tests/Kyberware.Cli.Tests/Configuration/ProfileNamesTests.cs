using Kyberware.Cli.Configuration;

namespace Kyberware.Cli.Tests.Configuration;

public sealed class ProfileNamesTests
{
    [Theory]
    [InlineData("default")]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("prod-eu_2")]
    [InlineData("9lives")]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234")]
    public void Accepts_valid_names(string name)
    {
        Assert.True(ProfileNames.IsValid(name));
        ProfileNames.EnsureValid(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-default")]
    [InlineData("_default")]
    [InlineData("Default")]
    [InlineData("prod eu")]
    [InlineData("prod.eu")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("café")]
    [InlineData("a2345678901234567890123456789012345678901234567890123456789012345")]
    public void Rejects_invalid_names(string name)
    {
        Assert.False(ProfileNames.IsValid(name));

        CliException error = Assert.Throws<CliException>(() => ProfileNames.EnsureValid(name));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Fact]
    public void Rejects_null()
    {
        Assert.False(ProfileNames.IsValid(null));
        Assert.Throws<CliException>(() => ProfileNames.EnsureValid(null));
    }

    [Fact]
    public void The_error_does_not_repeat_the_rejected_name()
    {
        const string LooksLikeAKey = "kyberware_AbCdEf12_ThisIsNotARealSecretButShapedLikeOne000000000";

        CliException error = Assert.Throws<CliException>(() => ProfileNames.EnsureValid(LooksLikeAKey));

        Assert.DoesNotContain(LooksLikeAKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_profile_name_is_valid()
    {
        Assert.Equal("default", ProfileNames.Default);
        Assert.True(ProfileNames.IsValid(ProfileNames.Default));
    }

    [Theory]
    [InlineData("default", "oidc", "default.oidc")]
    [InlineData("default", "oidc-1", "default.oidc-1")]
    [InlineData("prod-eu_2", "oidc-8", "prod-eu_2.oidc-8")]
    [InlineData("ci", "a2345678901234567890123456789012", "ci.a2345678901234567890123456789012")]
    [InlineData("0", "9", "0.9")]
    public void An_entry_is_the_profile_name_a_dot_and_the_suffix(string profile, string suffix, string entry)
    {
        Assert.Equal(entry, ProfileNames.Entry(profile, suffix));
        Assert.True(ProfileNames.IsValidEntry(entry));
        ProfileNames.EnsureValidEntry(entry);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-oidc")]
    [InlineData("Oidc")]
    [InlineData("oidc_1")]
    [InlineData("oidc.1")]
    [InlineData("oidc 1")]
    [InlineData("a23456789012345678901234567890123")]
    public void An_entry_suffix_follows_its_rule(string suffix)
    {
        Assert.Throws<ArgumentException>(() => ProfileNames.Entry("default", suffix));
    }

    [Fact]
    public void An_entry_of_an_invalid_profile_is_a_usage_error()
    {
        CliException error = Assert.Throws<CliException>(() => ProfileNames.Entry("Not Valid", "oidc"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("a")]
    [InlineData("default.oidc")]
    [InlineData("ci-1.oidc-8")]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234.a2345678901234567890123456789012")]
    public void Accepts_valid_entries(string entry)
    {
        Assert.True(ProfileNames.IsValidEntry(entry));
        ProfileNames.EnsureValidEntry(entry);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".oidc")]
    [InlineData("default.")]
    [InlineData("default.OIDC")]
    [InlineData("default.oidc.x")]
    [InlineData("default..oidc")]
    [InlineData("default.-oidc")]
    [InlineData("default.oidc_1")]
    [InlineData("Default.oidc")]
    [InlineData("../default.oidc")]
    [InlineData("default.a23456789012345678901234567890123")]
    [InlineData(".availability-probe")]
    public void Rejects_invalid_entries(string entry)
    {
        Assert.False(ProfileNames.IsValidEntry(entry));

        CliException error = Assert.Throws<CliException>(() => ProfileNames.EnsureValidEntry(entry));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Fact]
    public void Rejects_a_null_entry()
    {
        Assert.False(ProfileNames.IsValidEntry(null));
        Assert.Throws<CliException>(() => ProfileNames.EnsureValidEntry(null));
    }
}
