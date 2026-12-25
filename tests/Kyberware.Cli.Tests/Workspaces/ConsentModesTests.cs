using Kyberware.Cli.Workspaces;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class ConsentModesTests
{
    [Fact]
    public void The_modes_run_from_the_narrowest_to_the_widest()
    {
        Assert.Equal(["off", "aggregate_only", "full"], ConsentModes.All);
        Assert.Equal("off", ConsentModes.Off);
        Assert.Equal("aggregate_only", ConsentModes.AggregateOnly);
        Assert.Equal("full", ConsentModes.Full);
    }

    [Theory]
    [InlineData("off", 0)]
    [InlineData("aggregate_only", 1)]
    [InlineData("full", 2)]
    [InlineData("FULL", 2)]
    [InlineData("Aggregate_Only", 1)]
    public void Each_mode_has_its_rank_ignoring_case(string mode, int rank)
    {
        Assert.Equal(rank, ConsentModes.Rank(mode));
    }

    [Theory]
    [InlineData("strict")]
    [InlineData("aggregate-only")]
    [InlineData(" full ")]
    [InlineData("")]
    [InlineData(null)]
    public void An_unknown_mode_has_no_rank(string? mode)
    {
        Assert.Null(ConsentModes.Rank(mode));
    }

    [Theory]
    [InlineData("off", "clicks are counted without data about the visitor; installs and SDK events are still stored")]
    [InlineData("aggregate_only", "clicks are stored with country, device and a hash of the IP address; no install is matched to a click")]
    [InlineData("full", "installs are matched to clicks for visitors who consent (deferred deep linking)")]
    [InlineData("Full", "installs are matched to clicks for visitors who consent (deferred deep linking)")]
    public void Each_mode_has_its_meaning(string mode, string meaning)
    {
        Assert.Equal(meaning, ConsentModes.Meaning(mode));
    }

    [Fact]
    public void An_unknown_mode_has_no_meaning()
    {
        Assert.Null(ConsentModes.Meaning("strict"));
    }

    [Theory]
    [InlineData("off", "off · clicks are counted without data about the visitor; installs and SDK events are still stored")]
    [InlineData(
        "aggregate_only",
        "aggregate_only · clicks are stored with country, device and a hash of the IP address; no install is matched to a click")]
    [InlineData("full", "full · installs are matched to clicks for visitors who consent (deferred deep linking)")]
    [InlineData("strict", "strict")]
    [InlineData("str‮ict", "str�ict")]
    public void A_mode_is_described_with_its_meaning_and_an_unknown_one_as_sent(string mode, string described)
    {
        Assert.Equal(described, ConsentModes.Describe(mode));
    }
}
