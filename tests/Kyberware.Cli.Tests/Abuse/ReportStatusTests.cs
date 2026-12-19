using Kyberware.Cli.Abuse;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class ReportStatusTests
{
    private const string UseOneOf = " is not a known status. Use one of: new, triaged, confirmed, rejected, resolved.";

    [Fact]
    public void The_sets_hold_the_server_statuses_in_order()
    {
        Assert.Equal(["new", "triaged", "confirmed", "rejected", "resolved"], ReportStatus.All.ToArray());
        Assert.Equal(["new", "triaged", "confirmed"], ReportStatus.Open.ToArray());
        Assert.Equal(["rejected", "resolved"], ReportStatus.Closed.ToArray());
        Assert.Equal(["triaged", "confirmed", "rejected", "resolved"], ReportStatus.Decisions.ToArray());
    }

    [Theory]
    [InlineData("new", "new")]
    [InlineData("triaged", "triaged")]
    [InlineData("confirmed", "confirmed")]
    [InlineData("rejected", "rejected")]
    [InlineData("resolved", "resolved")]
    [InlineData("NEW", "new")]
    [InlineData(" Triaged ", "triaged")]
    public void A_status_filter_is_trimmed_and_in_lower_case(string text, string expected) =>
        Assert.Equal(expected, ReportStatus.ParseFilter(text));

    [Theory]
    [InlineData("open", "\"open\"")]
    [InlineData("", "\"\"")]
    [InlineData("  ", "\"\"")]
    [InlineData("new,triaged", "\"new,triaged\"")]
    public void An_unknown_status_filter_is_a_usage_error_that_names_the_statuses(string text, string echo)
    {
        CliException error = Assert.Throws<CliException>(() => ReportStatus.ParseFilter(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(echo + UseOneOf, error.Message);
    }

    [Fact]
    public void A_key_typed_as_a_status_is_not_echoed()
    {
        CliException error = Assert.Throws<CliException>(() => ReportStatus.ParseFilter(CliHarness.ApiKey));

        Assert.Equal("\"[redacted]\"" + UseOneOf, error.Message);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("triaged", "triaged")]
    [InlineData("confirmed", "confirmed")]
    [InlineData("Rejected", "rejected")]
    [InlineData(" RESOLVED ", "resolved")]
    public void A_decision_is_trimmed_and_in_lower_case(string text, string expected) =>
        Assert.Equal(expected, ReportStatus.ParseDecision(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_missing_decision_names_the_option(string? text)
    {
        CliException error = Assert.Throws<CliException>(() => ReportStatus.ParseDecision(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Choose the decision with --decision triaged, confirmed, rejected or resolved.", error.Message);
    }

    [Theory]
    [InlineData("new")]
    [InlineData(" New ")]
    public void A_report_cannot_be_set_back_to_new(string text)
    {
        CliException error = Assert.Throws<CliException>(() => ReportStatus.ParseDecision(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("A report cannot be set back to new. Use triaged, confirmed, rejected or resolved.", error.Message);
    }

    [Fact]
    public void An_unknown_decision_is_echoed_redacted()
    {
        CliException plain = Assert.Throws<CliException>(() => ReportStatus.ParseDecision("closed"));
        CliException key = Assert.Throws<CliException>(() => ReportStatus.ParseDecision(CliHarness.ApiKey));

        Assert.Equal("\"closed\" is not a decision. Use triaged, confirmed, rejected or resolved.", plain.Message);
        Assert.Equal("\"[redacted]\" is not a decision. Use triaged, confirmed, rejected or resolved.", key.Message);
        Assert.Equal(ExitCodes.Usage, key.ExitCode);
    }
}
