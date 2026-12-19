using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// Where the steps of a single sign-on go (the address to open, the device code, the waiting lines and the paste
/// question): standard output in the table format, standard error in JSON, YAML and CSV, so standard output keeps only
/// the result document there.
/// </summary>
internal static class SignInWriter
{
    /// <summary>The writer of the steps: <see cref="CliContext.Output"/>, or a table writer on standard error.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The writer.</returns>
    public static IOutputWriter For(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsMachineFormat ? new OutputWriter(context.Stderr, context.Stderr, OutputFormat.Table) : context.Output;
    }

    /// <summary>The prompt of the paste question, on the stream of the steps.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The prompt.</returns>
    public static IUserPrompt PromptFor(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsMachineFormat ? context.PromptOn(context.Stderr) : context.Prompt;
    }

    /// <summary>Whether the stream of the steps is a terminal: standard output in a table, else standard error.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns><see langword="true"/> when the steps reach a person.</returns>
    public static bool StepsOnTerminal(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsMachineFormat ? !context.Environment.IsErrorRedirected : !context.Environment.IsOutputRedirected;
    }

    /// <summary>The console of the steps, to end the line of a question that was cancelled.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <returns><see cref="CliContext.Stdout"/> in a table, else <see cref="CliContext.Stderr"/>.</returns>
    public static IAnsiConsole StepsConsole(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsMachineFormat ? context.Stderr : context.Stdout;
    }
}
