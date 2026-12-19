using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class ServerAddressTests
{
    [Theory]
    [InlineData("https://go.example.com", "https://go.example.com")]
    [InlineData("https://go.example.com/", "https://go.example.com")]
    [InlineData("  go.example.com  ", "https://go.example.com")]
    [InlineData("HTTPS://Go.Example.com/", "https://go.example.com")]
    [InlineData("http://localhost:5080", "http://localhost:5080")]
    [InlineData("https://example.com/kyberware/", "https://example.com/kyberware")]
    [InlineData("https://go.example.com/?x=1#top", "https://go.example.com")]
    public void Normalises_an_address(string input, string expected)
    {
        Assert.Equal(expected, ServerAddress.Format(ServerAddress.Parse(input)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://go.example.com")]
    [InlineData("https://user:secret@go.example.com")]
    [InlineData("https://")]
    public void Refuses_an_unusable_address_without_repeating_it(string input)
    {
        CliException ex = Assert.Throws<CliException>(() => ServerAddress.Parse(input));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CliHarness.ApiKey)]
    [InlineData("https://" + CliHarness.ApiKey)]
    [InlineData("https://" + CliHarness.ApiKey + "/")]
    [InlineData("https://go.example.com/" + CliHarness.ApiKey)]
    [InlineData("https://go.example.com/base/" + CliHarness.ApiKey + "/")]
    public void Refuses_a_key_given_as_the_address_without_repeating_it(string input)
    {
        CliException ex = Assert.Throws<CliException>(() => ServerAddress.Parse(input));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Contains("looks like an API key", ex.Message, StringComparison.Ordinal);
        string text = ex.Message + " " + ex.Hint;
        Assert.False(
            text.Contains(CliHarness.SecretPart, StringComparison.OrdinalIgnoreCase),
            "The message repeats the secret part of the key.");
    }

    [Fact]
    public void A_stored_address_shaped_like_a_key_never_counts_as_the_same_server()
    {
        Assert.False(ServerAddress.Same("https://" + CliHarness.ApiKey, ServerAddress.Parse("go.example.com")));
    }

    [Theory]
    [InlineData("http://go.example.com", true)]
    [InlineData("https://go.example.com", false)]
    [InlineData("http://localhost:5080", false)]
    [InlineData("http://127.0.0.1:5080", false)]
    public void Knows_when_requests_are_unencrypted(string input, bool expected)
    {
        Assert.Equal(expected, ServerAddress.IsUnencrypted(ServerAddress.Parse(input)));
    }

    [Fact]
    public void Compares_addresses_after_normalising()
    {
        Assert.True(ServerAddress.Same("https://Go.Example.com/", ServerAddress.Parse("go.example.com")));
        Assert.False(ServerAddress.Same("https://other.example.com", ServerAddress.Parse("go.example.com")));
        Assert.False(ServerAddress.Same(null, ServerAddress.Parse("go.example.com")));
    }
}
