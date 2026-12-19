using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Infrastructure;

/// <summary>Asks questions with Spectre.Console prompts on a terminal.</summary>
/// <remarks>
/// A question can hold text from the server, such as a rule id or a template name, so its control
/// characters are replaced with <see cref="TerminalText.Escape(string)"/> before it reaches the
/// terminal, as on every other output path. The question is markup, which still shows an emoji code
/// such as <c>:fire:</c> as the emoji; a typed confirmation therefore asks for a name only when
/// <see cref="Confirmation.IsTypeable(string)"/> says it is shown as it is.
/// </remarks>
internal sealed class ConsolePrompt : IUserPrompt
{
    /// <summary>The console that shows the question and reads the answer.</summary>
    private readonly IAnsiConsole _console;

    /// <summary>Creates the prompt.</summary>
    /// <param name="console">The console that shows the question and reads the answer.</param>
    public ConsolePrompt(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
    }

    /// <inheritdoc/>
    public Task<string> AskAsync(string question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        TextPrompt<string> prompt = new(TerminalText.Escape(question));
        return prompt.ShowAsync(_console, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Spectre writes a default value into the prompt as markup without escaping it, so a default
    /// holding <c>[</c> would break the prompt. The default is therefore shown here, after the question,
    /// through <see cref="TerminalText.Escape(string)"/> as the question is, and Spectre's own display of
    /// it is turned off; the echo of the default after Enter goes through
    /// <see cref="TerminalText.Sanitize(string)"/>. The answer for Enter alone, or for blanks only, is
    /// the default itself.
    /// </remarks>
    public async Task<string> AskOptionalAsync(string question, string defaultValue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(defaultValue);

        TextPrompt<string> prompt;
        if (defaultValue.Length == 0)
        {
            prompt = new TextPrompt<string>(TerminalText.Escape(question)).AllowEmpty();
        }
        else
        {
            string markup = TerminalText.Escape(question) + " [green](" + TerminalText.Escape(defaultValue) + ")[/]";
            prompt = new TextPrompt<string>(markup)
                .AllowEmpty()
                .DefaultValue(defaultValue)
                .HideDefaultValue()
                .WithConverter(TerminalText.Sanitize);
        }

        string? answer = await prompt.ShowAsync(_console, cancellationToken);
        return string.IsNullOrWhiteSpace(answer) ? defaultValue : answer;
    }

    /// <inheritdoc/>
    public Task<string> AskSecretAsync(string question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        TextPrompt<string> prompt = new TextPrompt<string>(TerminalText.Escape(question)).Secret();
        return prompt.ShowAsync(_console, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ConfirmationPrompt prompt = new(TerminalText.Escape(question)) { DefaultValue = defaultAnswer };
        return prompt.ShowAsync(_console, cancellationToken);
    }
}
