using System.CommandLine;

namespace Kyberware.Cli.Completion;

/// <summary>Finds commands, options and arguments in the finished command tree, and pins their help names.</summary>
internal static class CompletionSymbols
{
    /// <summary>Finds a command by its path of names below a root, comparing names ordinally.</summary>
    /// <param name="root">The command to start from, normally the root command.</param>
    /// <param name="path">The names, for example <c>["profile", "use"]</c>; empty for the root itself.</param>
    /// <returns>The command, or <see langword="null"/> when a name is not found.</returns>
    public static Command? FindCommand(Command root, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);

        Command current = root;
        foreach (string name in path)
        {
            Command? next = null;
            foreach (Command subcommand in current.Subcommands)
            {
                if (string.Equals(subcommand.Name, name, StringComparison.Ordinal))
                {
                    next = subcommand;
                    break;
                }
            }

            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    /// <summary>Finds an option of a command by its name, for example <c>--status</c>, comparing ordinally.</summary>
    /// <param name="command">The command.</param>
    /// <param name="name">The option name.</param>
    /// <returns>The option, or <see langword="null"/>.</returns>
    public static Option? FindOption(Command command, string name)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(name);

        foreach (Option option in command.Options)
        {
            if (string.Equals(option.Name, name, StringComparison.Ordinal))
            {
                return option;
            }
        }

        return null;
    }

    /// <summary>Finds an argument of a command by its name, for example <c>platform</c>, comparing ordinally.</summary>
    /// <param name="command">The command.</param>
    /// <param name="name">The argument name.</param>
    /// <returns>The argument, or <see langword="null"/>.</returns>
    public static Argument? FindArgument(Command command, string name)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(name);

        foreach (Argument argument in command.Arguments)
        {
            if (string.Equals(argument.Name, name, StringComparison.Ordinal))
            {
                return argument;
            }
        }

        return null;
    }

    /// <summary>
    /// Gives an option without a help name the one help shows anyway, its name without the leading dashes, so a
    /// completion source attached later does not turn its help label into <c>&lt;a|b|c&gt;</c>.
    /// </summary>
    /// <param name="option">The option.</param>
    /// <remarks>
    /// System.CommandLine builds the label of a symbol without a help name from its completion sources, calling them
    /// all, so a dynamic source would also read <c>config.json</c> during <c>--help</c>.
    /// </remarks>
    public static void PinHelpName(Option option)
    {
        ArgumentNullException.ThrowIfNull(option);

        if (string.IsNullOrWhiteSpace(option.HelpName))
        {
            option.HelpName = option.Name.TrimStart('-', '/');
        }
    }

    /// <summary>
    /// Gives an argument without a help name its name as help name, the same <c>&lt;name&gt;</c> help shows anyway, so a
    /// completion source attached later does not change its help label.
    /// </summary>
    /// <param name="argument">The argument.</param>
    public static void PinHelpName(Argument argument)
    {
        ArgumentNullException.ThrowIfNull(argument);

        if (string.IsNullOrWhiteSpace(argument.HelpName))
        {
            argument.HelpName = argument.Name;
        }
    }
}
