using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class ConsolePromptTests
{
    /// <summary>
    /// A rule id or template name as a workspace member could store it: an OSC 52 clipboard write, a
    /// window title, cursor-up, erase-line and a carriage return that would rewrite the question.
    /// </summary>
    private const string Hostile = "ios\u001b]52;c;ZWNobyBoaQ==\u0007\u001b]0;pwned\u0007\u001b[1A\u001b[2K\rx[y]";

    /// <summary>How <see cref="Hostile"/> must appear on the terminal.</summary>
    private const string Shown = "ios�]52;c;ZWNobyBoaQ==��]0;pwned��[1A�[2K�x[y]";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_yes_or_no_question_shows_server_text_without_control_characters(bool colors)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, colors), "y\r"));

        bool answer = await prompt.ConfirmAsync(
            "Remove rule \"" + Hostile + "\" (rule 1 of 2) from go.example.com/autumn?", false, TestContext.Current.CancellationToken);

        Assert.True(answer);
        AssertSafe(output.ToString(), "Remove rule \"" + Shown + "\" (rule 1 of 2) from go.example.com/autumn?", colors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_typed_question_shows_server_text_without_control_characters(bool colors)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, colors), "promo\r"));

        string answer = await prompt.AskAsync("Type " + Hostile + " to delete template promo:", TestContext.Current.CancellationToken);

        Assert.Equal("promo", answer);
        AssertSafe(output.ToString(), "Type " + Shown + " to delete template promo:", colors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_secret_question_shows_its_text_without_control_characters(bool colors)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, colors), "kyb_secret\r"));

        string answer = await prompt.AskSecretAsync("API key for " + Hostile + ":", TestContext.Current.CancellationToken);

        Assert.Equal("kyb_secret", answer);
        string written = output.ToString();
        AssertSafe(written, "API key for " + Shown + ":", colors);
        Assert.DoesNotContain("kyb_secret", written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_typed_answer_cannot_hold_control_characters()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "Spring\tsale\u0007\r"));

        string answer = await prompt.AskAsync("Type Spring sale to delete template promo:", TestContext.Current.CancellationToken);

        Assert.Equal("Springsale", answer);
    }

    [Fact]
    public async Task A_typed_question_still_shows_emoji_codes_as_emoji()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "promo\r"));

        _ = await prompt.AskAsync("Type Sale :fire: 2026 to delete template promo:", TestContext.Current.CancellationToken);

        Assert.Contains("Type Sale \U0001F525 2026 to delete template promo:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_optional_question_answers_its_default_for_Enter_alone()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "\r"));

        string answer = await prompt.AskOptionalAsync("Slug, the part after go.example.com/:", "autumn", TestContext.Current.CancellationToken);

        Assert.Equal("autumn", answer);
        Assert.Contains("Slug, the part after go.example.com/: (autumn)", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_optional_question_with_an_empty_default_answers_the_empty_string_for_Enter_alone()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "\r"));

        string answer = await prompt.AskOptionalAsync(
            "App Store id, the digits after \"id\" in its App Store address (Enter to skip):",
            string.Empty,
            TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, answer);
        Assert.Contains(
            "App Store id, the digits after \"id\" in its App Store address (Enter to skip):",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("autumn")]
    public async Task An_optional_question_answers_what_was_typed(string defaultValue)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "winter\r"));

        string answer = await prompt.AskOptionalAsync("Slug (Enter for a generated one):", defaultValue, TestContext.Current.CancellationToken);

        Assert.Equal("winter", answer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_optional_question_shows_server_text_without_control_characters(bool colors)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, colors), "\r"));

        string answer = await prompt.AskOptionalAsync("Slug for " + Hostile + " (Enter to skip):", string.Empty, TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, answer);
        AssertSafe(output.ToString(), "Slug for " + Shown + " (Enter to skip):", colors);
    }

    [Fact]
    public async Task An_optional_question_shows_a_default_with_square_brackets_as_it_is()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        ConsolePrompt prompt = new(new KeyedConsole(ConsoleFactory.Create(output, false), "\r"));

        string answer = await prompt.AskOptionalAsync("Title:", "Sale [bold]", TestContext.Current.CancellationToken);

        Assert.Equal("Sale [bold]", answer);
        Assert.Contains("Title: (Sale [bold])", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks that the question appears with its control characters replaced and that none of the
    /// stored escape sequences reached the output. With colors on, Spectre's own styling may still
    /// write ESC, so only the stored sequences are looked for then.
    /// </summary>
    private static void AssertSafe(string written, string shownQuestion, bool colors)
    {
        Assert.Contains(shownQuestion, written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b]", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[1A", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[2K", written, StringComparison.Ordinal);
        if (!colors)
        {
            Assert.DoesNotContain("\u001b", written, StringComparison.Ordinal);
        }
    }
}
