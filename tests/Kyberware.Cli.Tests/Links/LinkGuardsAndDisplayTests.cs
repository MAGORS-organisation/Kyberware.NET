using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkGuardsAndDisplayTests
{
    [Fact]
    public void A_quarantined_link_cannot_be_written()
    {
        LinkResponse link = LinkTestSupport.Link(json => json["quarantined_at"] = "2026-11-30T08:00:00+00:00");

        CliException error = Assert.Throws<CliException>(() => LinkGuards.EnsureWritable(link));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("Link go.example.com/autumn is quarantined, so it cannot be changed.", error.Message);
        Assert.Equal(
            "A link is quarantined after an abuse report or a failed safety check, and only the instance operator can "
                + "release it; `kyberware abuse reports` shows the reports against your links.",
            error.Hint);
    }

    [Fact]
    public void Any_other_link_can_be_written()
    {
        LinkGuards.EnsureWritable(LinkTestSupport.Link(json => json["is_active"] = false));
        LinkGuards.EnsureWritable(LinkTestSupport.Link());
    }

    [Theory]
    [InlineData("https://go.example.com/autumn", "go.example.com/autumn")]
    [InlineData("HTTP://go.example.com:8080/autumn", "go.example.com:8080/autumn")]
    [InlineData("go.example.com/autumn", "go.example.com/autumn")]
    public void The_short_link_has_no_scheme(string shortUrl, string expected) =>
        Assert.Equal(expected, LinkDisplay.ShortLink(shortUrl));

    [Theory]
    [InlineData("Slug", false, "autumn")]
    [InlineData("Slug", true, "go.example.com/autumn")]
    [InlineData("ShortUrl", false, "go.example.com/autumn")]
    [InlineData("Id", false, "go.example.com/autumn")]
    public void Hints_repeat_a_bare_slug_only_when_it_was_typed_without_a_domain(string kind, bool domainGiven, string expected)
    {
        ResolvedLink resolved = new(LinkTestSupport.Link(), Enum.Parse<LinkReferenceKind>(kind), "Autumn", domainGiven);

        Assert.Equal(expected, LinkDisplay.HintReference(resolved));
    }

    [Theory]
    [InlineData(false, 1, "autumn")]
    [InlineData(false, 0, "autumn")]
    [InlineData(true, 1, "go.example.com/autumn")]
    [InlineData(false, 2, "go.example.com/autumn")]
    public void Hints_for_a_new_link_use_the_short_link_when_a_slug_could_become_ambiguous(bool domainGiven, int domainCount, string expected) =>
        Assert.Equal(expected, LinkDisplay.HintReference(LinkTestSupport.Link(), domainGiven, domainCount));
}
