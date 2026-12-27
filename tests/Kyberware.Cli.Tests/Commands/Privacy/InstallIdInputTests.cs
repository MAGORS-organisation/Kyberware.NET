using Kyberware.Cli.Commands.Privacy;

namespace Kyberware.Cli.Tests.Commands.Privacy;

public sealed class InstallIdInputTests
{
    private const string CopyHint = "Copy the id exactly as the Kyberware SDK reported it.";

    private const string Example = "3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13";

    [Theory]
    [InlineData(Example)]
    [InlineData("3F9C2A7E-51D0-4C8E-9A61-0B7D2E4F8C13")]
    [InlineData("a.b")]
    [InlineData("web:visitor-42")]
    public void A_valid_id_stays_as_it_is(string text) =>
        Assert.Equal(text, InstallIdInput.Parse(text));

    [Fact]
    public void An_id_of_512_characters_is_accepted() =>
        Assert.Equal(new string('a', 512), InstallIdInput.Parse(new string('a', 512)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_id_asks_for_one(string? text)
    {
        CliException error = Assert.Throws<CliException>(() => InstallIdInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the install id, for example 3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13.", error.Message);
        Assert.Equal(CopyHint, error.Hint);
    }

    [Theory]
    [InlineData(CliHarness.ApiKey)]
    [InlineData(" " + CliHarness.ApiKey + "\n")]
    [InlineData(WorkspaceFixtures.SdkSecret)]
    public void A_key_is_not_sent(string text)
    {
        CliException error = Assert.Throws<CliException>(() => InstallIdInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("This looks like a Kyberware key, not an install id, so it was not sent.", error.Message);
        Assert.Equal(
            "Give the install id the Kyberware SDK reported. If this is a real key, it is now in your shell history: revoke it if it still works.",
            error.Hint);
    }

    [Fact]
    public void An_id_of_513_characters_is_refused_with_its_length()
    {
        CliException error = Assert.Throws<CliException>(() => InstallIdInput.Parse(new string('a', 513)));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("An install id has at most 512 characters; this one has 513.", error.Message);
        Assert.Equal(CopyHint, error.Hint);
    }

    /// <summary>
    /// An older server stored such an id. Without its white space, it is another id, and the answer would say that nothing
    /// is stored.
    /// </summary>
    [Theory]
    [InlineData("a\tb")]
    [InlineData("a b")]
    [InlineData("a\u00A0b")]
    [InlineData("a\u2028b")]
    [InlineData("a\u0007b")]
    [InlineData("a\u009Bb")]
    [InlineData(" " + Example)]
    [InlineData(Example + "\n")]
    [InlineData("\u00A0" + Example)]
    public void White_space_and_control_characters_are_refused(string text)
    {
        CliException error = Assert.Throws<CliException>(() => InstallIdInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("An install id has no spaces or control characters.", error.Message);
        Assert.Equal(
            CopyHint + " If it has such a character there too, ask the operator of your Kyberware server to erase it.",
            error.Hint);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("/")]
    [InlineData(".")]
    [InlineData("..")]
    public void An_id_the_path_would_change_is_refused(string text)
    {
        CliException error = Assert.Throws<CliException>(() => InstallIdInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "The CLI cannot erase an install id that contains / or is . or ..: the API reads the id from the URL path, where these change its meaning.",
            error.Message);
        Assert.Equal("Ask the operator of your Kyberware server to erase it.", error.Hint);
    }

    [Fact]
    public void The_checks_run_in_order()
    {
        CliException tooLongWithSpaces = Assert.Throws<CliException>(() => InstallIdInput.Parse("a " + new string('b', 600)));
        CliException spacesAndSlash = Assert.Throws<CliException>(() => InstallIdInput.Parse("a /b"));

        Assert.StartsWith("An install id has at most 512 characters", tooLongWithSpaces.Message, StringComparison.Ordinal);
        Assert.Equal("An install id has no spaces or control characters.", spacesAndSlash.Message);
    }

    [Fact]
    public void Display_marks_hidden_characters()
    {
        Assert.Equal(Example, InstallIdInput.Display(Example));
        Assert.Equal("abc\uFFFDdef", InstallIdInput.Display("abc\u202Edef"));
    }

    [Theory]
    [InlineData(Example, Example)]
    [InlineData("web:visitor-42.a_b", "web:visitor-42.a_b")]
    [InlineData("a;b", "<install-id>")]
    [InlineData("-abc", "<install-id>")]
    [InlineData("$(id)", "<install-id>")]
    [InlineData("abc\u202Edef", "<install-id>")]
    public void A_command_reference_never_carries_shell_syntax(string installId, string expected) =>
        Assert.Equal(expected, InstallIdInput.CommandReference(installId));

    [Theory]
    [InlineData("3F9C2A7E-51D0-4C8E-9A61-0B7D2E4F8C13", Example)]
    [InlineData("3f9c2a7e-51d0-4c8e-9a61-0B7D2E4F8C13", Example)]
    [InlineData(Example, null)]
    [InlineData("3F9C2A7E51D04C8E9A610B7D2E4F8C13", null)]
    [InlineData("WEB-VISITOR", null)]
    public void An_upper_case_guid_gets_its_lower_case_form_suggested(string installId, string? expected) =>
        Assert.Equal(expected, InstallIdInput.LowerCaseSuggestion(installId));

    [Theory]
    [InlineData(Example, "/api/v1/privacy/installs/" + Example)]
    [InlineData("a%b", "/api/v1/privacy/installs/a%25b")]
    [InlineData("a?b", "/api/v1/privacy/installs/a%3Fb")]
    [InlineData("a#b", "/api/v1/privacy/installs/a%23b")]
    [InlineData("caf\u00E9", "/api/v1/privacy/installs/caf%C3%A9")]
    public void The_path_escapes_the_id(string installId, string expected) =>
        Assert.Equal(expected, PrivacyApi.Install(installId));
}
