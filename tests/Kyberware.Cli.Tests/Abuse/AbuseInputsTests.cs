using Kyberware.Cli.Abuse;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class AbuseInputsTests
{
    private const string ReportInvalid = "Name the abuse report by its id or at least the last 8 characters of it.";

    private const string LinkIdHint =
        "`kyberware abuse queue` shows the link id of each report, and `kyberware links get <link>` the id of a link of your own workspace.";

    private const string KeyHint =
        "Remove the key from it. If it is a real key, it is now in your shell history: revoke it if it still works.";

    [Theory]
    [InlineData(AbuseFixtures.ReportA)]
    [InlineData("01a22be645287c1d9e426b0f3a2c1d57")]
    [InlineData("  01a22be6-4528-7c1d-9e42-6b0f3a2c1d57 ")]
    public void A_whole_id_in_the_D_or_N_form_is_an_id(string text)
    {
        ReportReference reference = AbuseInputs.ParseReport(text);

        Assert.Equal(Guid.Parse(AbuseFixtures.ReportA), reference.Id);
        Assert.Null(reference.Short);
        Assert.Equal(text.Trim(), reference.Text);
    }

    [Theory]
    [InlineData("3a2c1d57", "3a2c1d57")]
    [InlineData(" 3A2C1D57 ", "3A2C1D57")]
    [InlineData("9e42-6b0f3a2c1d57", "9e42-6b0f3a2c1d57")]
    public void The_last_8_characters_or_more_are_a_short_form(string text, string expected)
    {
        ReportReference reference = AbuseInputs.ParseReport(text);

        Assert.Null(reference.Id);
        Assert.Equal(expected, reference.Short);
        Assert.Equal(expected, reference.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("3a2c1d5")]
    [InlineData("3a2c-1d5")]
    [InlineData("zz2c1d57")]
    [InlineData("report-1")]
    [InlineData(CliHarness.ApiKey)]
    public void Anything_else_is_refused_without_echoing_it(string text)
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseReport(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(ReportInvalid, error.Message);
        Assert.Null(error.Hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_or_blank_note_is_refused(string? text)
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseNote(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Give the reasons with --note: what was decided and why.", error.Message);
    }

    [Fact]
    public void A_note_of_4000_characters_is_accepted_after_trimming()
    {
        string note = new('x', AbuseInputs.MaxNoteLength);

        Assert.Equal(note, AbuseInputs.ParseNote("  " + note + "\t"));
    }

    [Fact]
    public void A_note_of_4001_characters_is_refused_with_its_length()
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseNote(new string('x', 4001)));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--note may have at most 4000 characters; this one has 4,001.", error.Message);
    }

    [Fact]
    public void A_note_with_a_key_is_not_sent()
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseNote("Reported with " + CliHarness.ApiKey + " by mistake."));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The note contains something that looks like a Kyberware key, so it was not sent.", error.Message);
        Assert.Equal(KeyHint, error.Hint);
        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_reason_is_worded_for_the_quarantine_or_the_release()
    {
        CliException quarantine = Assert.Throws<CliException>(() => AbuseInputs.ParseReason(null, lifting: false));
        CliException release = Assert.Throws<CliException>(() => AbuseInputs.ParseReason(" ", lifting: true));

        Assert.Equal("Give the reason with --reason: why the link is withdrawn.", quarantine.Message);
        Assert.Equal("Give the reason with --reason: why the quarantine is lifted.", release.Message);
        Assert.Equal(ExitCodes.Usage, quarantine.ExitCode);
        Assert.Equal(ExitCodes.Usage, release.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_reason_may_have_1000_characters_after_trimming(bool lifting)
    {
        string reason = new('r', AbuseInputs.MaxReasonLength);

        Assert.Equal(reason, AbuseInputs.ParseReason(" " + reason + " ", lifting));
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseReason(reason + "r", lifting));
        Assert.Equal("--reason may have at most 1000 characters; this one has 1,001.", error.Message);
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Fact]
    public void A_reason_with_a_key_is_not_sent()
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseReason(CliHarness.OtherApiKey, lifting: true));

        Assert.Equal("The reason contains something that looks like a Kyberware key, so it was not sent.", error.Message);
        Assert.Equal(KeyHint, error.Hint);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("reason")]
    public void EnsureNoKey_names_what_it_refused(string what)
    {
        AbuseInputs.EnsureNoKey("A plain statement of reasons.", what);
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.EnsureNoKey("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.sig", what));

        Assert.Equal("The " + what + " contains something that looks like a Kyberware key, so it was not sent.", error.Message);
    }

    [Theory]
    [InlineData("7319422148110589953", 7319422148110589953L)]
    [InlineData("007", 7L)]
    [InlineData(" 1 ", 1L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public void A_link_id_is_a_positive_decimal(string text, long expected) =>
        Assert.Equal(expected, AbuseInputs.ParseLinkId(text));

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-1", "-1")]
    [InlineData("+1", "+1")]
    [InlineData("12345678901234567890", "12345678901234567890")]
    [InlineData("9223372036854775808", "9223372036854775808")]
    [InlineData("autumn", "autumn")]
    [InlineData("https://go.example.com/autumn", "https://go.example.com/autumn")]
    [InlineData("", "")]
    public void Anything_else_is_not_a_link_id(string text, string echo)
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseLinkId(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("\"" + echo + "\" is not a link id. A link id is a number such as 7319422148110589953.", error.Message);
        Assert.Equal(LinkIdHint, error.Hint);
    }

    [Fact]
    public void A_key_typed_as_a_link_id_is_not_echoed()
    {
        CliException error = Assert.Throws<CliException>(() => AbuseInputs.ParseLinkId(CliHarness.ApiKey));

        Assert.StartsWith("\"[redacted]\" is not a link id.", error.Message, StringComparison.Ordinal);
    }
}
