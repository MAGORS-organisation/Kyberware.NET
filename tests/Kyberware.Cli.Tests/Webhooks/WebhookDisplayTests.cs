using Kyberware.Cli.Webhooks;

namespace Kyberware.Cli.Tests.Webhooks;

public sealed class WebhookDisplayTests
{
    [Theory]
    [InlineData("https://hooks.example.com/kyberware", "hooks.example.com/kyberware")]
    [InlineData("https://hooks.example.com:443/kyberware", "hooks.example.com/kyberware")]
    [InlineData("http://hooks.example.com:80/kyberware", "hooks.example.com/kyberware")]
    [InlineData("https://hooks.example.com:8443/kyberware", "hooks.example.com:8443/kyberware")]
    [InlineData("http://hooks.example.com:8080/kyberware", "hooks.example.com:8080/kyberware")]
    [InlineData("http://hooks.example.com:443/kyberware", "hooks.example.com:443/kyberware")]
    public void The_address_names_a_port_only_when_it_is_not_the_scheme_s_default(string url, string address)
    {
        Assert.Equal(address, WebhookDisplay.ShortUrl(url));
    }

    [Theory]
    [InlineData("https://hooks.example.com/", "hooks.example.com")]
    [InlineData("https://hooks.example.com", "hooks.example.com")]
    [InlineData("https://hooks.example.com:8443/", "hooks.example.com:8443")]
    [InlineData("https://hooks.example.com/kyberware/", "hooks.example.com/kyberware/")]
    [InlineData("https://hooks.example.com/a/b", "hooks.example.com/a/b")]
    public void A_lone_slash_is_left_out_of_the_address(string url, string address)
    {
        Assert.Equal(address, WebhookDisplay.ShortUrl(url));
    }

    [Fact]
    public void The_address_holds_no_scheme_query_or_fragment()
    {
        const string url = "https://hooks.example.com/kyberware?token=s3cr3t#section";

        Assert.Equal("hooks.example.com/kyberware", WebhookDisplay.ShortUrl(url));
        Assert.Equal("hooks.example.com", WebhookDisplay.Host(url));
    }

    [Theory]
    [InlineData("https://hooks.example.com/kyberware")]
    [InlineData("https://hooks.example.com:8443/kyberware")]
    [InlineData("http://hooks.example.com/")]
    public void The_host_has_no_port_and_no_path(string url)
    {
        Assert.Equal("hooks.example.com", WebhookDisplay.Host(url));
    }

    [Fact]
    public void The_host_is_lower_case()
    {
        Assert.Equal("hooks.example.com", WebhookDisplay.Host("https://HOOKS.Example.COM/Kyberware"));
        Assert.Equal("hooks.example.com/Kyberware", WebhookDisplay.ShortUrl("https://HOOKS.Example.COM/Kyberware"));
    }

    [Fact]
    public void A_unicode_host_is_shown_in_its_ascii_form()
    {
        Assert.Equal("xn--bcher-kva.example", WebhookDisplay.Host("https://bücher.example/hook"));
        Assert.Equal("xn--bcher-kva.example/hook", WebhookDisplay.ShortUrl("https://bücher.example/hook"));
    }

    [Fact]
    public void An_ipv6_host_keeps_its_brackets_in_the_address()
    {
        const string url = "https://[2001:db8::1]:8443/kyberware";

        Assert.Equal("2001:db8::1", WebhookDisplay.Host(url));
        Assert.Equal("[2001:db8::1]:8443/kyberware", WebhookDisplay.ShortUrl(url));
    }

    [Theory]
    [InlineData("hooks.example.com/kyberware", "hooks.example.com/kyberware")]
    [InlineData("not a url", "not a url")]
    [InlineData("not a url\u001b‮", "not a url��")]
    [InlineData("", "")]
    public void A_url_that_does_not_parse_is_shown_as_it_is_made_visible(string url, string shown)
    {
        Assert.Equal(shown, WebhookDisplay.Host(url));
        Assert.Equal(shown, WebhookDisplay.ShortUrl(url));
    }

    [Fact]
    public void A_path_alone_is_shown_as_it_is_on_every_platform()
    {
        // Linux and macOS parse "/kyberware" as a file URL without a host; Windows does not parse it.
        Assert.Equal("/kyberware", WebhookDisplay.Host("/kyberware"));
        Assert.Equal("/kyberware", WebhookDisplay.ShortUrl("/kyberware"));
    }

    [Fact]
    public void Control_and_format_characters_in_a_url_never_reach_the_terminal()
    {
        const string url = "https://hooks.example.com/‮kyberware\u001b";

        Assert.DoesNotContain('\u001b', WebhookDisplay.ShortUrl(url));
        Assert.DoesNotContain('‮', WebhookDisplay.ShortUrl(url));
        Assert.DoesNotContain('\u001b', WebhookDisplay.Host(url));
        Assert.DoesNotContain('‮', WebhookDisplay.Host(url));
    }
}
