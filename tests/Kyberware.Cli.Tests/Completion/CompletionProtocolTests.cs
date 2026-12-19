using Kyberware.Cli.Completion;

namespace Kyberware.Cli.Tests.Completion;

public sealed class CompletionProtocolTests
{
    [Fact]
    public void Format_writes_one_line_per_candidate_with_a_tab_before_the_description()
    {
        CompletionAnswer answer = new(
            [new CompletionCandidate("login", "Sign in"), new CompletionCandidate("links", null), new CompletionCandidate("logout", "")],
            Files: false);

        Assert.Equal("login\tSign in\nlinks\nlogout\n", CompletionProtocol.Format(answer));
    }

    [Fact]
    public void Format_uses_line_feeds_only_and_ends_with_one()
    {
        string text = CompletionProtocol.Format(new CompletionAnswer([new CompletionCandidate("a", "b"), new CompletionCandidate("c", null)], Files: false));

        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.NotEqual('\n', text[^2]);
    }

    [Fact]
    public void Format_writes_the_files_line_only_when_there_is_no_candidate()
    {
        Assert.Equal(":files\n", CompletionProtocol.Format(new CompletionAnswer([], Files: true)));
        Assert.Equal(CompletionProtocol.FilesLine + "\n", CompletionProtocol.Format(new CompletionAnswer([], Files: true)));
        Assert.Equal("svg\n", CompletionProtocol.Format(new CompletionAnswer([new CompletionCandidate("svg", null)], Files: true)));
    }

    [Fact]
    public void Format_writes_nothing_for_no_answer()
    {
        Assert.Equal(string.Empty, CompletionProtocol.Format(CompletionAnswer.None));
        Assert.Equal(string.Empty, CompletionProtocol.Format(new CompletionAnswer([], Files: false)));
    }

    [Theory]
    [InlineData("links:read")]
    [InlineData("https://kyberware.example.com")]
    [InlineData("aggregate_only")]
    [InlineData("L")]
    [InlineData("app-or-store")]
    [InlineData("_x")]
    [InlineData("1.0.0")]
    public void Safe_values_are_accepted(string value) =>
        Assert.True(CompletionProtocol.IsSafeValue(value));

    [Theory]
    [InlineData("a b")]
    [InlineData("a\"b")]
    [InlineData("a'b")]
    [InlineData("a$b")]
    [InlineData("a`b")]
    [InlineData("a;b")]
    [InlineData("a|b")]
    [InlineData("a\\b")]
    [InlineData("-a")]
    [InlineData(":files")]
    [InlineData("a\n")]
    [InlineData("a\tb")]
    [InlineData("")]
    [InlineData("caf\u00e9")]
    public void Unsafe_values_are_refused(string value) =>
        Assert.False(CompletionProtocol.IsSafeValue(value));

    [Fact]
    public void A_value_may_have_at_most_two_hundred_characters()
    {
        Assert.True(CompletionProtocol.IsSafeValue(new string('a', 200)));
        Assert.False(CompletionProtocol.IsSafeValue(new string('a', 201)));
        Assert.False(CompletionProtocol.IsSafeValue(null));
    }

    [Theory]
    [InlineData("links", true)]
    [InlineData("sdk-keys", true)]
    [InlineData("replay-dead", true)]
    [InlineData("2fa", true)]
    [InlineData("Links", false)]
    [InlineData("-links", false)]
    [InlineData("links_list", false)]
    [InlineData("links list", false)]
    [InlineData("links\n", false)]
    [InlineData("", false)]
    public void Command_names_are_lower_case_letters_digits_and_hyphens(string name, bool expected) =>
        Assert.Equal(expected, CompletionProtocol.IsSafeCommandName(name));

    [Fact]
    public void A_command_name_may_have_at_most_sixty_four_characters()
    {
        Assert.True(CompletionProtocol.IsSafeCommandName(new string('a', 64)));
        Assert.False(CompletionProtocol.IsSafeCommandName(new string('a', 65)));
    }

    [Theory]
    [InlineData("--output", true)]
    [InlineData("--no-color", true)]
    [InlineData("--og-title", true)]
    [InlineData("-o", false)]
    [InlineData("--Output", false)]
    [InlineData("---x", false)]
    [InlineData("/?", false)]
    [InlineData("-?", false)]
    [InlineData("--x_y", false)]
    [InlineData("--", false)]
    [InlineData("--x\n", false)]
    public void Option_names_are_two_dashes_and_a_safe_name(string name, bool expected) =>
        Assert.Equal(expected, CompletionProtocol.IsSafeOptionName(name));

    [Fact]
    public void Describe_keeps_the_first_sentence()
    {
        Assert.Equal(
            "The profile to use",
            CompletionProtocol.Describe("The profile to use. Default: KYBERWARE_PROFILE, then the current profile."));
    }

    [Fact]
    public void Describe_drops_one_final_period()
    {
        Assert.Equal("Sign out of a profile", CompletionProtocol.Describe("Sign out of a profile."));
        Assert.Equal("Wait..", CompletionProtocol.Describe("Wait..."));
        Assert.Equal("No period", CompletionProtocol.Describe("No period"));
    }

    [Fact]
    public void Describe_removes_backticks()
    {
        Assert.Equal(
            "Print the completion script for bash",
            CompletionProtocol.Describe("Print the completion script for bash. Load it with `eval \"$(kyberware completion bash)\"` in ~/.bashrc."));
        Assert.Equal("Run kyberware status first", CompletionProtocol.Describe("Run `kyberware status` first."));
    }

    [Fact]
    public void Describe_collapses_white_space_and_replaces_control_characters()
    {
        Assert.Equal("Tabs and spaces collapse", CompletionProtocol.Describe("  Tabs\tand \t  spaces   collapse  "));
        Assert.Equal("Line?break", CompletionProtocol.Describe("Line\nbreak"));
        Assert.Equal("An ?[31m escape", CompletionProtocol.Describe("An \u001b[31m escape"));
    }

    [Fact]
    public void Describe_replaces_every_character_outside_printable_ascii()
    {
        // An accented e, a check mark and U+202E, a format character that Reveal turns into U+FFFD first.
        Assert.Equal("Caf? ? ?", CompletionProtocol.Describe("Caf\u00e9 \u2713 \u202e"));
        Assert.Equal("Tick ?", CompletionProtocol.Describe("Tick \u2713."));
    }

    [Fact]
    public void Describe_keeps_eighty_characters_and_cuts_a_longer_text_at_its_last_space()
    {
        string eighty = string.Join(' ', Enumerable.Repeat("abcdefghi", 8)).PadRight(80, 'x');
        Assert.Equal(80, eighty.Length);
        Assert.Equal(eighty, CompletionProtocol.Describe(eighty));

        string longer = eighty + "y";
        string? cut = CompletionProtocol.Describe(longer);

        Assert.NotNull(cut);
        Assert.EndsWith("...", cut, StringComparison.Ordinal);
        Assert.True(cut.Length <= CompletionProtocol.MaxDescriptionLength);
        string head = longer[..77];
        Assert.Equal(head[..head.LastIndexOf(' ', StringComparison.Ordinal)] + "...", cut);
    }

    [Fact]
    public void Describe_cuts_a_long_word_without_spaces_at_seventy_seven_characters()
    {
        string word = new('w', 120);

        Assert.Equal(new string('w', 77) + "...", CompletionProtocol.Describe(word));
    }

    [Fact]
    public void Describe_cuts_at_seventy_seven_when_the_last_space_comes_early()
    {
        string text = "Short " + new string('w', 100);

        Assert.Equal(text[..77] + "...", CompletionProtocol.Describe(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("``")]
    public void Describe_gives_no_description_for_nothing(string? text) =>
        Assert.Null(CompletionProtocol.Describe(text));
}
