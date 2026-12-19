using Kyberware.Cli.Domains;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DomainInputsTests
{
    [Theory]
    [InlineData("go.example.com", "go.example.com")]
    [InlineData("  GO.Example.COM.  ", "go.example.com")]
    [InlineData("www.go.example.com", "go.example.com")]
    [InlineData("https://go.example.com:8443/path?q=1", "go.example.com")]
    [InlineData("BÜCHER.example", "xn--bcher-kva.example")]
    public void A_host_is_read_the_way_the_server_stores_it(string text, string host)
    {
        Assert.Equal(host, DomainInputs.ParseHost(text));
    }

    [Theory]
    [InlineData("", "\"\" is not a domain name. Use a host such as go.example.com.")]
    [InlineData("   ", "\"\" is not a domain name. Use a host such as go.example.com.")]
    [InlineData(" not a host ", "\"not a host\" is not a domain name. Use a host such as go.example.com.")]
    [InlineData("go_example.com", "\"go_example.com\" is not a domain name. Use a host such as go.example.com.")]
    [InlineData("https://", "\"https://\" is not a domain name. Use a host such as go.example.com.")]
    public void Anything_else_is_a_usage_error(string text, string message)
    {
        CliException error = Assert.Throws<CliException>(() => DomainInputs.ParseHost(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void A_key_pasted_as_the_host_is_not_repeated()
    {
        CliException error = Assert.Throws<CliException>(() => DomainInputs.ParseHost(CliHarness.ApiKey));

        Assert.Equal("\"[redacted]\" is not a domain name. Use a host such as go.example.com.", error.Message);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }
}
