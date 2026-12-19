using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class TerminalTextTests
{
    [Fact]
    public void Sanitize_replaces_control_characters_and_turns_tabs_into_spaces()
    {
        string value = "a\tb" + OutputSamples.Esc + "[2Jc" + (char)0x9B + "d";

        string expected = "a b" + TerminalText.Replacement + "[2Jc" + TerminalText.Replacement + "d";
        Assert.Equal(expected, TerminalText.Sanitize(value));
    }

    [Fact]
    public void Sanitize_returns_safe_text_unchanged()
    {
        const string value = "Acme · workspace (acme) ✓";

        Assert.Same(value, TerminalText.Sanitize(value));
    }

    [Fact]
    public void Escape_doubles_markup_brackets()
    {
        Assert.Equal("[[red]]x[[/]]", TerminalText.Escape("[red]x[/]"));
    }

    [Theory]
    [InlineData("one", new[] { "one" })]
    [InlineData("a\nb", new[] { "a", "b" })]
    [InlineData("a\r\nb\rc", new[] { "a", "b", "c" })]
    [InlineData("", new[] { "" })]
    public void SplitLines_understands_every_line_ending(string text, string[] expected)
    {
        Assert.Equal(expected, TerminalText.SplitLines(text));
    }

    [Theory]
    [InlineData("com.example.\u202Eshop", "com.example.\uFFFDshop")]
    [InlineData("a\u200Bb\u200Dc\uFEFFd", "a\uFFFDb\uFFFDc\uFFFDd")]
    [InlineData("\u2066admin\u2069", "\uFFFDadmin\uFFFD")]
    public void Reveal_replaces_format_characters(string value, string expected)
    {
        Assert.Equal(expected, TerminalText.Reveal(value));
    }

    [Fact]
    public void Reveal_replaces_a_tag_character_outside_the_basic_plane_with_one_replacement()
    {
        Assert.Equal("x\uFFFDy", TerminalText.Reveal("x\U000E0041y"));
    }

    [Fact]
    public void Reveal_replaces_an_unpaired_surrogate()
    {
        Assert.Equal("a\uFFFDb", TerminalText.Reveal("a\uD800b"));
    }

    [Fact]
    public void Reveal_sanitizes_control_characters_too()
    {
        string value = "a\tb" + OutputSamples.Esc + "[2J\u202Ec";

        string expected = "a b" + TerminalText.Replacement + "[2J" + TerminalText.Replacement + "c";
        Assert.Equal(expected, TerminalText.Reveal(value));
    }

    [Theory]
    [InlineData("Spring sale · 2026 ✓")]
    [InlineData("com.example.shop")]
    [InlineData("Sale \U0001F525 [bold]")]
    public void Reveal_returns_visible_text_unchanged(string value)
    {
        Assert.Same(value, TerminalText.Reveal(value));
    }

    [Fact]
    public void CsvField_replaces_c0_and_c1_controls_and_a_carriage_return_but_keeps_tabs_and_line_feeds()
    {
        string value = "a\tb\nc" + OutputSamples.Esc + "[31md\re" + (char)0x85 + "f" + (char)0x9B + "g" + (char)0x7F + "h";

        string r = new(TerminalText.Replacement, 1);
        Assert.Equal("a\tb\nc" + r + "[31md" + r + "e" + r + "f" + r + "g" + r + "h", TerminalText.CsvField(value));
    }

    [Theory]
    [InlineData("Acme · workspace ✓")]
    [InlineData("two\tcolumns\nand lines")]
    [InlineData("")]
    public void CsvField_returns_safe_text_unchanged(string value)
    {
        Assert.Same(value, TerminalText.CsvField(value));
    }
}
