using System.CommandLine;
using System.CommandLine.Completions;

using Kyberware.Cli.Commands.Domains;
using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Rules;

namespace Kyberware.Cli.Completion;

/// <summary>
/// The closed sets of parts 4 to 6, which no part 7 area owns, attached to their options and arguments from here, and
/// the <c>--output</c> values in the lower case the CLI documents.
/// </summary>
/// <remarks>
/// Every part 7 area attaches the values of its own options; these symbols belong to files of parts 4 to 6, so the
/// table keeps them here. Each value is the text the command accepts, taken from the command's help name, description
/// or vocabulary.
/// </remarks>
internal static class LegacyCompletionValues
{
    /// <summary>The entries in the order they are attached.</summary>
    public static IReadOnlyList<LegacyValue> All { get; } =
    [
        ForOption(string.Empty, "--output", Plain("table", "json", "yaml", "csv"), replace: true),
        ForArgument("apps add", "platform", Plain("ios", "android")),
        ForOption("domains add", "--consent-mode", Plain(DomainOptions.Off, DomainOptions.AggregateOnly, DomainOptions.Full)),
        ForOption(
            "domains edit",
            "--consent-mode",
            Plain(DomainOptions.Off, DomainOptions.AggregateOnly, DomainOptions.Full, DomainOptions.Inherit)),
        ForOption("keys create", "--role", Plain("owner", "admin", "editor", "viewer")),
        ForOption("keys create", "--scope", PlainOf(KeyScopes.All)),
        ForOption("links list", "--status", Plain("active", "scheduled", "expired", "archived", "quarantined")),
        ForOption("links import", "--format", Plain("ndjson", "csv")),
        ForOption("links import", "--from", Plain("firebase")),
        ForOption("links qr", "--format", Plain("svg", "png")),
        ForOption("links qr", "--ecc", Plain("L", "M", "Q", "H")),
        ForOption("links rules add", "--platform", Described(ClientVocabulary.Platforms)),
        ForOption("links rules add", "--channel", Described(ClientVocabulary.Channels)),
        ForOption("links rules add", "--then", Plain("web", "app-or-store", "store-only", "app-only", "block")),
        ForOption("links rules add", "--interstitial", Plain("auto", "always", "never")),
        ForOption("links test", "--preset", PlainOf(SimulationPresets.All.Select(preset => preset.Name))),
        ForOption("links test", "--platform", Described(ClientVocabulary.Platforms)),
        ForOption("links test", "--channel", Described(ClientVocabulary.Channels)),
    ];

    /// <summary>
    /// Attaches every entry: finds its symbol (an entry without a command path among the global options), skips it when
    /// it is missing, pins a blank help name, and adds a source with the values; an entry with
    /// <see cref="LegacyValue.Replace"/> first removes the sources the symbol has, any other leaves a symbol that already
    /// has a source alone. Attaching twice to one tree changes nothing.
    /// </summary>
    /// <param name="root">The root command, which already holds every other command.</param>
    /// <param name="options">The global options of the tree.</param>
    public static void Attach(RootCommand root, GlobalOptions options)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(options);

        foreach (LegacyValue entry in All)
        {
            switch (Find(root, options, entry))
            {
                case Option option:
                    CompletionSymbols.PinHelpName(option);
                    Apply(option.CompletionSources, entry);
                    break;
                case Argument argument:
                    CompletionSymbols.PinHelpName(argument);
                    Apply(argument.CompletionSources, entry);
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>The symbol of an entry.</summary>
    /// <param name="root">The root command.</param>
    /// <param name="options">The global options.</param>
    /// <param name="entry">The entry.</param>
    /// <returns>The option or argument, or <see langword="null"/> when the tree does not have it.</returns>
    private static Symbol? Find(RootCommand root, GlobalOptions options, LegacyValue entry)
    {
        if (entry.CommandPath.Count == 0 && !entry.IsArgument)
        {
            foreach (Option global in options.All)
            {
                if (string.Equals(global.Name, entry.SymbolName, StringComparison.Ordinal))
                {
                    return global;
                }
            }

            return null;
        }

        Command? command = CompletionSymbols.FindCommand(root, entry.CommandPath);
        if (command is null)
        {
            return null;
        }

        return entry.IsArgument
            ? CompletionSymbols.FindArgument(command, entry.SymbolName)
            : CompletionSymbols.FindOption(command, entry.SymbolName);
    }

    /// <summary>Adds the source of an entry to a symbol's sources, as <see cref="Attach"/> describes.</summary>
    /// <param name="sources">The completion sources of the symbol.</param>
    /// <param name="entry">The entry.</param>
    private static void Apply(List<Func<CompletionContext, IEnumerable<CompletionItem>>> sources, LegacyValue entry)
    {
        if (entry.Replace)
        {
            sources.Clear();
        }
        else if (sources.Count > 0)
        {
            return;
        }

        IReadOnlyList<(string Value, string? Description)> values = entry.Values;
        sources.Add(_ => Items(values));
    }

    /// <summary>The completion items of the values, in order, each with its description as detail.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The items.</returns>
    private static IEnumerable<CompletionItem> Items(IReadOnlyList<(string Value, string? Description)> values)
    {
        foreach ((string value, string? description) in values)
        {
            yield return new CompletionItem(value, detail: description);
        }
    }

    /// <summary>The entry of an option.</summary>
    /// <param name="commandPath">
    /// The command below the root, its names separated by spaces, for example <c>links qr</c>; empty for a global option.
    /// </param>
    /// <param name="name">The option name, for example <c>--ecc</c>.</param>
    /// <param name="values">The values, in order.</param>
    /// <param name="replace">Whether the values replace the sources the option already has.</param>
    /// <returns>The entry.</returns>
    private static LegacyValue ForOption(
        string commandPath,
        string name,
        (string Value, string? Description)[] values,
        bool replace = false) =>
        new(CommandPathOf(commandPath), name, IsArgument: false, Replace: replace, values);

    /// <summary>The entry of an argument; it never replaces a source the argument already has.</summary>
    /// <param name="commandPath">The command below the root, its names separated by spaces, for example <c>apps add</c>.</param>
    /// <param name="name">The argument name, for example <c>platform</c>.</param>
    /// <param name="values">The values, in order.</param>
    /// <returns>The entry.</returns>
    private static LegacyValue ForArgument(string commandPath, string name, (string Value, string? Description)[] values) =>
        new(CommandPathOf(commandPath), name, IsArgument: true, Replace: false, values);

    /// <summary>The names of a command path written with spaces.</summary>
    /// <param name="commandPath">The path, for example <c>links rules add</c>; empty for the root.</param>
    /// <returns>The names, for example <c>["links", "rules", "add"]</c>.</returns>
    private static string[] CommandPathOf(string commandPath) =>
        commandPath.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Values without descriptions.</summary>
    /// <param name="values">The values, in order.</param>
    /// <returns>The values with no description.</returns>
    private static (string Value, string? Description)[] Plain(params ReadOnlySpan<string> values)
    {
        (string Value, string? Description)[] result = new (string Value, string? Description)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = (values[i], null);
        }

        return result;
    }

    /// <summary>Values without descriptions, from a vocabulary of the CLI.</summary>
    /// <param name="values">The values, in order.</param>
    /// <returns>The values with no description.</returns>
    private static (string Value, string? Description)[] PlainOf(IEnumerable<string> values) =>
        values.Select(value => (value, (string?)null)).ToArray();

    /// <summary>Names with the words the CLI shows for them, such as <c>ios</c> with <c>iPhone/iOS</c>.</summary>
    /// <param name="vocabulary">The names and display texts, in order.</param>
    /// <returns>The values, each described by its display text.</returns>
    private static (string Value, string? Description)[] Described(IReadOnlyList<(string Name, string Display)> vocabulary) =>
        vocabulary.Select(entry => (entry.Name, (string?)entry.Display)).ToArray();
}
