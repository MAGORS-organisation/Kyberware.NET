using Kyberware.Control.Features.Attribution;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The host of a reported URL says whose visitor an event is about. So the parser reads it also when the path cannot be a
/// short link.
/// </summary>
public sealed class LinkUrlParserTests
{
    [Theory]
    [InlineData("https://go.example.com/campaign")]
    [InlineData("https://go.example.com")]
    [InlineData("https://go.example.com/api/v1")]
    [InlineData("  HTTP://WWW.Go.Example.COM:8443/a/b?c=d#e  ")]
    [InlineData("https://visitor:secret@go.example.com./campaign")]
    public void TryReadHost_ReadsTheHostOfEachWebUrl(string url)
    {
        Assert.True(LinkUrlParser.TryReadHost(url, out string host));
        Assert.Equal("go.example.com", host);
    }

    /// <summary>A URL that is too long for a short link is still about a visitor of its host.</summary>
    [Fact]
    public void TryReadHost_ReadsTheHostOfALongUrl()
    {
        string url = "https://go.example.com/campaign?text=" + new string('a', 120_000);

        Assert.False(LinkUrlParser.TryParse(url, out _));
        Assert.True(LinkUrlParser.TryReadHost(url, out string host));
        Assert.Equal("go.example.com", host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("go.example.com/campaign")]
    [InlineData("/campaign")]
    [InlineData("myapp://go.example.com/campaign")]
    [InlineData("https://[::1]/campaign")]
    public void TryReadHost_RefusesATextWithoutTheHostOfAWebsite(string? url)
    {
        Assert.False(LinkUrlParser.TryReadHost(url, out string host));
        Assert.Empty(host);
    }
}
