using System.CommandLine;
using System.CommandLine.Completions;
using System.CommandLine.Parsing;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Kyberware.Cli.Completion;

/// <summary>
/// Answers a completion request from the command tree System.CommandLine already holds, so every command, option and
/// closed-set value any part of the CLI adds is completed without touching the shell scripts.
/// </summary>
/// <remarks>
/// <para>
/// The engine only parses: it never calls the server, builds an API client, opens a credential store, prompts, reads
/// standard input, expands <c>@file</c> words (it parses with the configuration of the directive, whose
/// <c>ResponseFileTokenReplacer</c> is <see langword="null"/>), writes <c>config.json</c> or runs a command action. The
/// only reading is that of the completion sources, which read nothing but <c>config.json</c>.
/// </para>
/// <para>
/// Matching is by prefix, ignoring case: PowerShell does not filter a native completer's results, and bash replaces the
/// word with whatever it gets. Only canonical option names are offered, never an alias.
/// </para>
/// </remarks>
internal static partial class CompletionEngine
{
    /// <summary>The most values one answer offers.</summary>
    public const int MaxCandidates = 200;

    /// <summary>
    /// Completes the last word of a command line.
    /// </summary>
    /// <param name="root">The root command of the tree.</param>
    /// <param name="line">The command line from the program word up to the cursor.</param>
    /// <param name="configuration">The parser configuration to parse the line with.</param>
    /// <returns>The candidates, or the request to complete file names, or nothing.</returns>
    /// <remarks>
    /// <list type="number">
    /// <item>The line is split into words; leading <c>NAME=value</c> and <c>env</c> words are skipped, and the next
    /// complete word is the program word. Without one, nothing is offered.</item>
    /// <item>A <c>--</c> among the words after it ends completion: everything after it is a value the CLI cannot know.</item>
    /// <item>The words are parsed (errors ignored); the options in scope are the command's own, then the recursive options
    /// of its ancestors, nearest first.</item>
    /// <item>After an option that takes a value: its values.</item>
    /// <item>A current word that starts with <c>-</c>: the option names.</item>
    /// <item>A command with visible subcommands: those whose name starts with the current word, in help order.</item>
    /// <item>The first argument that can take another value: its values (a hidden argument goes on to the last step).</item>
    /// <item>Nothing positional left and nothing typed yet: the option names.</item>
    /// </list>
    /// </remarks>
    public static CompletionAnswer Complete(RootCommand root, string line, ParserConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(configuration);

        // 1. The program word: the first complete word after the leading NAME=value and env words.
        CommandLineWords words = CommandLineWords.Split(line);
        int program = 0;
        while (program < words.Complete.Count && IsPrefixWord(words.Complete[program]))
        {
            program++;
        }

        if (program >= words.Complete.Count)
        {
            return CompletionAnswer.None;
        }

        // 2. After "--" every word is a positional value the CLI cannot know.
        string[] args = words.Complete.Skip(program + 1).ToArray();
        if (args.Contains("--", StringComparer.Ordinal))
        {
            return CompletionAnswer.None;
        }

        // 3. Parse what is complete; the errors of an unfinished line are expected.
        ParseResult parse = root.Parse(args, configuration);
        CommandResult commandResult = parse.CommandResult;
        Command command = commandResult.Command;
        List<Option> scope = Scope(commandResult);

        // 4. The value of the option just typed.
        if (parse.Tokens.Count > 0 && parse.Tokens[^1] is { Type: TokenType.Option } last
            && FindByToken(scope, last.Value) is { } valueOption
            && TakesValue(valueOption))
        {
            return Values(valueOption, valueOption.CompletionSources, parse, words);
        }

        // 5. Option names.
        if (words.Current.StartsWith('-', StringComparison.Ordinal))
        {
            return words.CurrentQuoted || words.Current.Contains('=', StringComparison.Ordinal)
                ? CompletionAnswer.None
                : Options(scope, parse, words.Current);
        }

        // 6. Subcommands, in help order.
        if (command.Subcommands.Any(subcommand => !subcommand.Hidden))
        {
            return words.CurrentQuoted ? CompletionAnswer.None : Subcommands(command, words.Current);
        }

        // 7. The next positional value.
        foreach (Argument argument in command.Arguments)
        {
            int given = parse.GetResult(argument)?.Tokens.Count ?? 0;
            if (given < argument.Arity.MaximumNumberOfValues)
            {
                if (argument.Hidden)
                {
                    // A hidden argument, such as the catcher of a key typed after login, offers nothing itself.
                    break;
                }

                return Values(argument, argument.CompletionSources, parse, words);
            }
        }

        // 8. Nothing positional left.
        return words.Current.Length == 0 && !words.CurrentQuoted
            ? Options(scope, parse, string.Empty)
            : CompletionAnswer.None;
    }

    /// <summary>
    /// Whether a word typed before the program word is skipped: a variable assignment such as
    /// <c>KYBERWARE_API_KEY=…</c> (<c>^[A-Za-z_][A-Za-z0-9_]*=</c>) or exactly <c>env</c>.
    /// </summary>
    /// <param name="word">The word, quotes removed.</param>
    /// <returns><see langword="true"/> for a word that comes before the program word.</returns>
    /// <remarks>
    /// The scripts already remove these words, so their values never reach the helper's arguments; the engine skips
    /// them again so a script of another version or a hand-typed call still completes right.
    /// </remarks>
    internal static bool IsPrefixWord(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return string.Equals(word, "env", StringComparison.Ordinal) || Assignment().IsMatch(word);
    }

    /// <summary>
    /// The options in scope of a command: its own in declaration order, then the recursive options of each ancestor,
    /// nearest first, each option once.
    /// </summary>
    /// <param name="result">The innermost command of the parse.</param>
    /// <returns>The options.</returns>
    private static List<Option> Scope(CommandResult result)
    {
        List<Option> scope = [];
        HashSet<Option> seen = [];
        foreach (Option option in result.Command.Options)
        {
            if (seen.Add(option))
            {
                scope.Add(option);
            }
        }

        for (SymbolResult? parent = result.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is not CommandResult ancestor)
            {
                continue;
            }

            foreach (Option option in ancestor.Command.Options)
            {
                if (option.Recursive && seen.Add(option))
                {
                    scope.Add(option);
                }
            }
        }

        return scope;
    }

    /// <summary>The option in scope whose name or one of whose aliases is a token's text.</summary>
    /// <param name="scope">The options in scope.</param>
    /// <param name="token">The text of an option token, for example <c>-o</c>.</param>
    /// <returns>The option, or <see langword="null"/>.</returns>
    private static Option? FindByToken(List<Option> scope, string token)
    {
        foreach (Option option in scope)
        {
            if (string.Equals(option.Name, token, StringComparison.Ordinal) || option.Aliases.Contains(token, StringComparer.Ordinal))
            {
                return option;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an option takes a value. A <see cref="bool"/> flag never does for completion: its arity is zero or one,
    /// which would otherwise offer <c>True</c> and <c>False</c> after <c>--json</c>.
    /// </summary>
    /// <param name="option">The option.</param>
    /// <returns><see langword="true"/> when a value follows the option.</returns>
    private static bool TakesValue(Option option) =>
        option.Arity.MaximumNumberOfValues > 0 && option.ValueType != typeof(bool) && option.ValueType != typeof(bool?);

    /// <summary>
    /// The option names that start with a prefix: every option in scope that is not hidden, has a safe name and was not
    /// given yet, unless it may be given again (an option that takes several values, such as <c>--tag</c>).
    /// </summary>
    /// <param name="scope">The options in scope.</param>
    /// <param name="parse">The parse of the complete words.</param>
    /// <param name="prefix">The typed start of the name.</param>
    /// <returns>The candidates, each described by the first sentence of its help text.</returns>
    private static CompletionAnswer Options(List<Option> scope, ParseResult parse, string prefix)
    {
        List<CompletionCandidate> candidates = [];
        foreach (Option option in scope)
        {
            if (option.Hidden
                || !CompletionProtocol.IsSafeOptionName(option.Name)
                || !option.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool given = parse.GetResult(option) is OptionResult { Implicit: false };
            if (given && option.Arity.MaximumNumberOfValues <= 1)
            {
                continue;
            }

            candidates.Add(new CompletionCandidate(option.Name, CompletionProtocol.Describe(option.Description)));
        }

        return new CompletionAnswer(candidates, Files: false);
    }

    /// <summary>The visible subcommands whose name starts with a prefix, in help order.</summary>
    /// <param name="command">The command.</param>
    /// <param name="prefix">The typed start of the name.</param>
    /// <returns>The candidates, each described by the first sentence of its help text.</returns>
    private static CompletionAnswer Subcommands(Command command, string prefix)
    {
        List<CompletionCandidate> candidates = [];
        foreach (Command subcommand in command.Subcommands)
        {
            if (!subcommand.Hidden
                && CompletionProtocol.IsSafeCommandName(subcommand.Name)
                && subcommand.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(new CompletionCandidate(subcommand.Name, CompletionProtocol.Describe(subcommand.Description)));
            }
        }

        return new CompletionAnswer(candidates, Files: false);
    }

    /// <summary>
    /// The values of an option or argument that start with the current word: the labels of its completion sources, in
    /// order, that are safe and not offered yet, at most <see cref="MaxCandidates"/>. A source that throws contributes
    /// nothing. A quoted current word gets no value. File names are asked for when no value is kept and the symbol takes
    /// a path.
    /// </summary>
    /// <param name="symbol">The option or argument.</param>
    /// <param name="sources">Its completion sources.</param>
    /// <param name="parse">The parse of the complete words.</param>
    /// <param name="words">The words of the line.</param>
    /// <returns>The answer.</returns>
    private static CompletionAnswer Values(
        Symbol symbol,
        List<Func<CompletionContext, IEnumerable<CompletionItem>>> sources,
        ParseResult parse,
        CommandLineWords words)
    {
        bool path = PathSymbols.IsPath(symbol);
        if (words.CurrentQuoted)
        {
            return new CompletionAnswer([], path);
        }

        CompletionContext context = parse.GetCompletionContext();
        List<CompletionCandidate> candidates = [];
        HashSet<string> kept = new(StringComparer.Ordinal);
        foreach (Func<CompletionContext, IEnumerable<CompletionItem>> source in sources.ToArray())
        {
            if (candidates.Count >= MaxCandidates)
            {
                break;
            }

            List<CompletionItem>? items = Invoke(source, context);
            if (items is null)
            {
                continue;
            }

            foreach (CompletionItem item in items)
            {
                if (CompletionProtocol.IsSafeValue(item.Label)
                    && item.Label.StartsWith(words.Current, StringComparison.OrdinalIgnoreCase)
                    && kept.Add(item.Label))
                {
                    candidates.Add(new CompletionCandidate(item.Label, CompletionProtocol.Describe(item.Detail)));
                    if (candidates.Count >= MaxCandidates)
                    {
                        break;
                    }
                }
            }
        }

        return new CompletionAnswer(candidates, candidates.Count == 0 && path);
    }

    /// <summary>Runs one completion source to the end.</summary>
    /// <param name="source">The source.</param>
    /// <param name="context">The completion context of the parse.</param>
    /// <returns>Its items, or <see langword="null"/> when it failed: a failing source contributes nothing.</returns>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A source belongs to any part of the CLI; whatever it throws, it offers nothing and the Tab still completes.")]
    private static List<CompletionItem>? Invoke(Func<CompletionContext, IEnumerable<CompletionItem>> source, CompletionContext context)
    {
        try
        {
            return source(context)?.ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>A variable assignment at the start of a word.</summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.CultureInvariant)]
    private static partial Regex Assignment();
}
