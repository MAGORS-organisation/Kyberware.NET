namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Asks the user a question at the terminal. Commands call it only when
/// <see cref="CliEnvironment.IsInteractive"/> is set; tests supply answers of their own.
/// </summary>
internal interface IUserPrompt
{
    /// <summary>Asks for a line of text that may be shown while typed.</summary>
    /// <param name="question">The question, plain text.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The answer, never empty.</returns>
    Task<string> AskAsync(string question, CancellationToken cancellationToken);

    /// <summary>
    /// Asks for a line of text that may be left empty: pressing Enter alone answers
    /// <paramref name="defaultValue"/>.
    /// </summary>
    /// <param name="question">The question, plain text.</param>
    /// <param name="defaultValue">The answer when the user just presses Enter; the empty string is allowed.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The answer, or <paramref name="defaultValue"/> for Enter alone; never <see langword="null"/>.</returns>
    Task<string> AskOptionalAsync(string question, string defaultValue, CancellationToken cancellationToken);

    /// <summary>Asks for a secret, such as an API key, without showing what is typed.</summary>
    /// <param name="question">The question, plain text.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The answer, never empty.</returns>
    Task<string> AskSecretAsync(string question, CancellationToken cancellationToken);

    /// <summary>Asks a yes or no question.</summary>
    /// <param name="question">The question, plain text.</param>
    /// <param name="defaultAnswer">The answer when the user just presses Enter.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns><see langword="true"/> for yes.</returns>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken);
}
