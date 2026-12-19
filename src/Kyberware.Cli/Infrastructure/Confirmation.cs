using System.Globalization;

using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// The confirmation questions of destructive commands. <c>--yes</c> answers them without asking;
/// without a terminal and without <c>--yes</c> the command stops with exit code
/// <see cref="ExitCodes.Usage"/>. The caller prints the "was kept" line when the answer is no.
/// </summary>
internal static class Confirmation
{
    /// <summary>Asks a yes or no question whose default answer is no.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="question">The question, for example <c>Remove rule "ios" (rule 1 of 3) from go.example.com/autumn?</c>.</param>
    /// <param name="action">What needs the confirmation, for the error without a terminal, for example <c>Removing rule "ios"</c>.</param>
    /// <param name="verb">The verb of the hint, for example <c>remove</c> in <c>Add --yes to remove it without asking.</c></param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns><see langword="true"/> when <c>--yes</c> was given or the user answered yes.</returns>
    /// <exception cref="CliException">There is no terminal to ask in and <c>--yes</c> was not given.</exception>
    public static async Task<bool> ConfirmAsync(
        CliContext context,
        string question,
        string action,
        string verb,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(question);

        if (context.AssumeYes)
        {
            return true;
        }

        EnsureTerminal(context, action, verb);
        return await context.Prompt.ConfirmAsync(question, defaultAnswer: false, cancellationToken);
    }

    /// <summary>
    /// Asks the user to type a name, for an action that cannot be undone: <c>Type &lt;expected&gt; to
    /// &lt;what&gt;:</c>. The answer counts when, trimmed, it equals the name ignoring case.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="what">
    /// What typing the name does, for example <c>delete go.example.com/autumn and its history (its slug
    /// becomes free again; this cannot be undone)</c>.
    /// </param>
    /// <param name="expected">The name to type, for example the slug <c>autumn</c>.</param>
    /// <param name="action">What needs the confirmation, for the error without a terminal, for example <c>Deleting link go.example.com/autumn</c>.</param>
    /// <param name="verb">The verb of the hint, for example <c>delete</c>.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns><see langword="true"/> when <c>--yes</c> was given or the user typed the name.</returns>
    /// <exception cref="CliException">There is no terminal to ask in and <c>--yes</c> was not given.</exception>
    public static async Task<bool> ConfirmByTypingAsync(
        CliContext context,
        string what,
        string expected,
        string action,
        string verb,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(what);
        ArgumentNullException.ThrowIfNull(expected);

        if (context.AssumeYes)
        {
            return true;
        }

        EnsureTerminal(context, action, verb);
        string answer = await context.Prompt.AskAsync("Type " + expected + " to " + what + ":", cancellationToken);
        return string.Equals(answer.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a name can be typed back from the question of <see cref="ConfirmByTypingAsync"/>, which
    /// shows it differently when it holds a control character (a tab shows as a space), a line or
    /// paragraph separator, an invisible format character, a space other than U+0020, U+FFFD, or an
    /// emoji code such as <c>:fire:</c>, which the question's markup shows as the emoji. Such a name
    /// can never be typed as it is, so the caller asks for something else, such as the id.
    /// </summary>
    /// <param name="name">The name, compared trimmed as the answer is.</param>
    /// <returns><see langword="true"/> when the user can type the name as the question shows it.</returns>
    public static bool IsTypeable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (TerminalText.IsUnsafe(c)
                || c == TerminalText.Replacement
                || (char.IsWhiteSpace(c) && c != ' ')
                || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                return false;
            }
        }

        return string.Equals(Emoji.Replace(trimmed), trimmed, StringComparison.Ordinal);
    }

    /// <summary>Stops the command when there is no terminal to ask in.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="action">What needs the confirmation.</param>
    /// <param name="verb">The verb of the hint.</param>
    /// <exception cref="CliException">Standard input or output is not a terminal.</exception>
    private static void EnsureTerminal(CliContext context, string action, string verb)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(verb);

        if (!context.Environment.IsInteractive)
        {
            throw new CliException(
                action + " needs a confirmation, and there is no terminal to ask in.",
                ExitCodes.Usage,
                "Add --yes to " + verb + " it without asking.");
        }
    }
}
