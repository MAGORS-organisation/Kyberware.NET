using Kyberware.Cli.Completion;

namespace Kyberware.Cli.Tests.Completion;

public sealed class CommandLineWordsTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t \t")]
    public void An_empty_or_blank_line_has_no_words(string line)
    {
        CommandLineWords words = CommandLineWords.Split(line);

        Assert.Empty(words.Complete);
        Assert.Equal(string.Empty, words.Current);
        Assert.False(words.CurrentQuoted);
    }

    [Fact]
    public void A_trailing_space_makes_every_word_complete_and_the_current_word_empty()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware links ");

        Assert.Equal(["kyberware", "links"], words.Complete);
        Assert.Equal(string.Empty, words.Current);
        Assert.False(words.CurrentQuoted);
    }

    [Fact]
    public void The_word_at_the_end_of_the_line_is_the_current_word()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware links li");

        Assert.Equal(["kyberware", "links"], words.Complete);
        Assert.Equal("li", words.Current);
        Assert.False(words.CurrentQuoted);
    }

    [Fact]
    public void Tabs_and_runs_of_spaces_separate_words()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware\tlinks   list \t --st");

        Assert.Equal(["kyberware", "links", "list"], words.Complete);
        Assert.Equal("--st", words.Current);
    }

    [Theory]
    [InlineData("kyberware 'a b' ", "a b")]
    [InlineData("kyberware \"a b\" ", "a b")]
    [InlineData("kyberware x'a b'y ", "xa by")]
    public void A_quoted_part_with_white_space_stays_one_word(string line, string expected)
    {
        CommandLineWords words = CommandLineWords.Split(line);

        Assert.Equal(["kyberware", expected], words.Complete);
        Assert.Equal(string.Empty, words.Current);
    }

    [Fact]
    public void Inside_double_quotes_an_escaped_quote_and_an_escaped_backslash_are_kept_and_a_lone_backslash_is_literal()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware \"say \\\"hi\\\" a\\\\b c\\d\" ");

        Assert.Equal(["kyberware", "say \"hi\" a\\b c\\d"], words.Complete);
    }

    [Fact]
    public void Inside_single_quotes_every_character_is_literal()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware 'a\\\"b' ");

        Assert.Equal(["kyberware", "a\\\"b"], words.Complete);
    }

    [Fact]
    public void An_escaped_space_outside_quotes_joins_the_word()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware my\\ file ");

        Assert.Equal(["kyberware", "my file"], words.Complete);
    }

    [Fact]
    public void A_backslash_at_the_end_of_the_line_adds_itself()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware dir\\");

        Assert.Equal(["kyberware"], words.Complete);
        Assert.Equal("dir\\", words.Current);
        Assert.False(words.CurrentQuoted);
    }

    [Theory]
    [InlineData("kyberware links create --title \"My", "My")]
    [InlineData("kyberware links create --title 'My li", "My li")]
    [InlineData("kyberware links create --title \"", "")]
    public void An_unterminated_quote_makes_the_current_word_quoted(string line, string current)
    {
        CommandLineWords words = CommandLineWords.Split(line);

        Assert.Equal(["kyberware", "links", "create", "--title"], words.Complete);
        Assert.Equal(current, words.Current);
        Assert.True(words.CurrentQuoted);
    }

    [Fact]
    public void A_closed_quote_in_the_current_word_still_marks_it_quoted()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware \"my\"fi");

        Assert.Equal("myfi", words.Current);
        Assert.True(words.CurrentQuoted);
    }

    [Fact]
    public void A_quoted_complete_word_followed_by_a_space_leaves_an_unquoted_current_word()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware \"My link\" ");

        Assert.Equal(["kyberware", "My link"], words.Complete);
        Assert.Equal(string.Empty, words.Current);
        Assert.False(words.CurrentQuoted);
    }

    [Fact]
    public void A_windows_path_loses_its_backslashes_but_stays_one_word()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware links import C:\\temp\\x ");

        Assert.Equal(["kyberware", "links", "import", "C:tempx"], words.Complete);
    }

    [Fact]
    public void An_empty_quoted_word_is_a_word()
    {
        CommandLineWords words = CommandLineWords.Split("kyberware '' ");

        Assert.Equal(["kyberware", string.Empty], words.Complete);
    }
}
