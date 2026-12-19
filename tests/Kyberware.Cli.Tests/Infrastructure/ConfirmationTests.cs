using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class ConfirmationTests
{
    private const string Action = "Deleting link go.example.com/autumn";

    private const string What = "delete go.example.com/autumn and its history (its slug becomes free again; this cannot be undone)";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_yes_or_no_question_returns_the_answer_with_no_as_the_default(bool answer)
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Prompt.Confirmations.Enqueue(answer);
        CliContext context = cli.CreateContext();

        bool confirmed = await Confirmation.ConfirmAsync(
            context, "Remove rule \"ios\" (rule 1 of 3) from go.example.com/autumn?", "Removing rule \"ios\"", "remove", TestContext.Current.CancellationToken);

        Assert.Equal(answer, confirmed);
        Assert.Equal(new[] { "Remove rule \"ios\" (rule 1 of 3) from go.example.com/autumn?" }, cli.Prompt.Questions);
    }

    [Theory]
    [InlineData("autumn", true)]
    [InlineData("  AUTUMN ", true)]
    [InlineData("autum", false)]
    [InlineData("go.example.com/autumn", false)]
    public async Task Typing_the_name_confirms_ignoring_case_and_surrounding_spaces(string typed, bool expected)
    {
        using CliHarness cli = new() { Interactive = true };
        cli.Prompt.Answers.Enqueue(typed);
        CliContext context = cli.CreateContext();

        bool confirmed = await Confirmation.ConfirmByTypingAsync(context, What, "autumn", Action, "delete", TestContext.Current.CancellationToken);

        Assert.Equal(expected, confirmed);
        Assert.Equal(new[] { "Type autumn to " + What + ":" }, cli.Prompt.Questions);
    }

    [Theory]
    [InlineData("Autumn")]
    [InlineData("  Spring sale  ")]
    [InlineData("Q4: launch")]
    [InlineData("a:b:c x[y] :)")]
    [InlineData("Café")]
    public void A_name_shown_as_it_is_can_be_typed(string name)
    {
        Assert.True(Confirmation.IsTypeable(name));
    }

    [Theory]
    [InlineData("Spring\tsale")]
    [InlineData("Bell\u0007")]
    [InlineData("Esc\u001b[2J")]
    [InlineData("Line\u2028break")]
    [InlineData("Next\u0085line")]
    [InlineData("Sale :fire: 2026")]
    [InlineData("Sale :FIRE: 2026")]
    [InlineData("Wide\u00a0space")]
    [InlineData("Hidden\u200bspace")]
    [InlineData("Turned\u202eround")]
    [InlineData("Byte\ufefforder")]
    [InlineData("Replaced\ufffd")]
    [InlineData("   ")]
    public void A_name_the_question_cannot_show_as_it_is_cannot_be_typed(string name)
    {
        Assert.False(Confirmation.IsTypeable(name));
    }

    [Fact]
    public async Task Yes_answers_both_questions_without_asking_even_without_a_terminal()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext("--yes");

        Assert.True(await Confirmation.ConfirmAsync(context, "Remove it?", "Removing rule \"ios\"", "remove", TestContext.Current.CancellationToken));
        Assert.True(await Confirmation.ConfirmByTypingAsync(context, What, "autumn", Action, "delete", TestContext.Current.CancellationToken));
        Assert.Empty(cli.Prompt.Questions);
    }

    [Fact]
    public async Task Without_a_terminal_both_questions_stop_with_a_usage_error()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();

        CliException typed = await Assert.ThrowsAsync<CliException>(
            () => Confirmation.ConfirmByTypingAsync(context, What, "autumn", Action, "delete", TestContext.Current.CancellationToken));
        CliException asked = await Assert.ThrowsAsync<CliException>(
            () => Confirmation.ConfirmAsync(context, "Remove it?", "Removing rule \"ios\"", "remove", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, typed.ExitCode);
        Assert.Equal("Deleting link go.example.com/autumn needs a confirmation, and there is no terminal to ask in.", typed.Message);
        Assert.Equal("Add --yes to delete it without asking.", typed.Hint);
        Assert.Equal("Removing rule \"ios\" needs a confirmation, and there is no terminal to ask in.", asked.Message);
        Assert.Equal("Add --yes to remove it without asking.", asked.Hint);
        Assert.Empty(cli.Prompt.Questions);
    }
}
