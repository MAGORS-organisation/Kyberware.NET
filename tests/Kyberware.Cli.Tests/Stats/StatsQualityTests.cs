using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsQualityTests
{
    [Theory]
    [InlineData("install_referrer", "install referrer")]
    [InlineData("login", "login")]
    [InlineData("claim_code", "claim code")]
    [InlineData("direct_open", "direct open")]
    [InlineData("probabilistic", "estimate")]
    [InlineData("none", "none")]
    [InlineData(" LOGIN ", "login")]
    [InlineData("fingerprint", "fingerprint (counted as not matched)")]
    [InlineData("a\u001B[31mb", "a\uFFFD[31mb (counted as not matched)")]
    public void Every_method_has_a_name_people_read(string matchType, string expected) =>
        Assert.Equal(expected, StatsQuality.MethodName(matchType));

    [Theory]
    [InlineData("install_referrer", "deterministic")]
    [InlineData("login", "deterministic")]
    [InlineData("claim_code", "deterministic")]
    [InlineData("direct_open", "deterministic")]
    [InlineData(" Direct_Open ", "deterministic")]
    [InlineData("probabilistic", "probabilistic")]
    [InlineData("none", "unmatched")]
    [InlineData("fingerprint", "unmatched")]
    [InlineData("", "unmatched")]
    public void Every_method_counts_in_the_group_the_server_counts_it_in(string matchType, string expected) =>
        Assert.Equal(expected, StatsQuality.Group(matchType));
}
