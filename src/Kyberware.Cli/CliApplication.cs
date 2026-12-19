using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Reflection;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Commands.Abuse;
using Kyberware.Cli.Commands.Apps;
using Kyberware.Cli.Commands.Completion;
using Kyberware.Cli.Commands.Domains;
using Kyberware.Cli.Commands.Export;
using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Commands.Links;
using Kyberware.Cli.Commands.Privacy;
using Kyberware.Cli.Commands.Setup;
using Kyberware.Cli.Commands.Stats;
using Kyberware.Cli.Commands.Status;
using Kyberware.Cli.Commands.Watch;
using Kyberware.Cli.Commands.Webhooks;
using Kyberware.Cli.Commands.Workspaces;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli;

/// <summary>
/// Builds and runs the <c>kyberware</c> command tree. The tree is created per invocation from a
/// <see cref="CliServices"/>, so tests can run it against fakes.
/// </summary>
internal static class CliApplication
{
    /// <summary>Description shown at the top of <c>kyberware --help</c>.</summary>
    internal const string Description = "Kyberware command-line interface. Operates a Kyberware server through its REST API.";

    /// <summary>What replaces a token that looks like an API key in an error message.</summary>
    private const string Redacted = ApiKeyShape.Redacted;

    /// <summary>
    /// The product version without build metadata, for example <c>1.0.0-a1</c>.
    /// </summary>
    internal static string ProductVersion { get; } = ReadProductVersion();

    /// <summary>Creates the root command with the global options and every module's commands.</summary>
    /// <param name="services">The services the commands run with.</param>
    /// <returns>The root command.</returns>
    internal static RootCommand CreateRootCommand(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        RootCommand root = new(Description);
        foreach (VersionOption version in root.Options.OfType<VersionOption>())
        {
            version.Action = new ProductVersionAction();
        }

        services.Options.AddTo(root);
        root.SetAction(_ =>
        {
            WriteWelcome(services.Stdout);
            return ExitCodes.Success;
        });

        // Help lists the commands in the order of the approved design tree.
        ICommandModule[] modules =
        [
            new AuthCommands(),
            new ProfileCommands(),
            new StatusModule(),
            new SetupModule(),
            new LinksModule(),
            new DomainsModule(),
            new AppsModule(),
            new WebhooksModule(),
            new StatsModule(),
            new WatchModule(),
            new AbuseModule(),
            new KeysModule(),
            new WorkspaceModule(),
            new WorkspacesModule(),
            new PrivacyModule(),
            new ExportModule(),
            new CompletionModule(),
        ];
        foreach (ICommandModule module in modules)
        {
            module.Register(root, services);
        }

        return root;
    }

    /// <summary>
    /// Parses and runs a command line. A command line that does not parse is reported on standard
    /// error and ends with <see cref="ExitCodes.Usage"/>.
    /// </summary>
    /// <param name="args">The command-line arguments, without the program name.</param>
    /// <param name="services">The services the commands run with.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The process exit code.</returns>
    internal static async Task<int> RunAsync(IReadOnlyList<string> args, CliServices services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(services);

        RootCommand root = CreateRootCommand(services);

        // No response files: `@name` would read a file named on the command line, and its errors
        // repeat the name, which can be a key typed after an '@'.
        ParseResult parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });

        if (parse.Action is ParseErrorAction)
        {
            CliContext context = new(services, parse);
            context.Output.Error(DescribeParseErrors(parse), verbose: false, traceId: null);
            return ExitCodes.Usage;
        }

        // ProcessTerminationTimeout = null: System.CommandLine installs no Ctrl+C handler of its own
        // (its default ends the process 2 seconds after Ctrl+C). Program.Main owns the signals and
        // cancels cancellationToken through CliServices.Interrupts.
        InvocationConfiguration invocation = new()
        {
            Output = services.Stdout,
            Error = services.Stderr,
            ProcessTerminationTimeout = null,
        };
        return await parse.InvokeAsync(invocation, cancellationToken);
    }

    /// <summary>
    /// Writes what <c>kyberware</c> without arguments shows: the header line, the usage, the first
    /// steps and where to find help.
    /// </summary>
    /// <param name="output">Standard output.</param>
    internal static void WriteWelcome(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);

        output.WriteLine("Kyberware CLI " + ProductVersion);
        output.WriteLine();
        output.WriteLine("Usage: kyberware <command> [options]");
        output.WriteLine();
        output.WriteLine("First steps:");
        output.WriteLine("  kyberware login    Sign in to a Kyberware server.");
        output.WriteLine("  kyberware setup    Set up your workspace step by step.");
        output.WriteLine("  kyberware status   Check the server and the workspace you are signed in to.");
        output.WriteLine();
        output.WriteLine("Run `kyberware --help` to list every command and option.");
    }

    /// <summary>
    /// The error for a command line that does not parse: every parse error on its own line, with any
    /// token that looks like an API key replaced, and a hint naming the help of the command.
    /// </summary>
    /// <param name="parse">The parse result with errors.</param>
    /// <returns>The error, with exit code <see cref="ExitCodes.Usage"/>.</returns>
    private static CliError DescribeParseErrors(ParseResult parse)
    {
        string[] secrets = parse.Tokens
            .Select(token => token.Value)
            .Concat(parse.UnmatchedTokens)
            .Where(ApiKeyShape.LooksLikeKey)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(token => token.Length)
            .ToArray();

        IEnumerable<string> messages = parse.Errors.Select(error => Redact(error.Message, secrets));
        string message = string.Join('\n', messages);
        if (message.Length == 0)
        {
            message = "The command line is not valid.";
        }

        return new CliError(message, "Run `" + CommandPath(parse.CommandResult) + " --help` to see the usage.", ExitCodes.Usage);
    }

    /// <summary>Replaces every secret-looking token in a message, then anything else that has the shape of a key.</summary>
    /// <param name="message">The message.</param>
    /// <param name="secrets">The tokens to hide, longest first.</param>
    /// <returns>The message without them.</returns>
    private static string Redact(string message, string[] secrets)
    {
        foreach (string secret in secrets)
        {
            message = message.Replace(secret, Redacted, StringComparison.Ordinal);
            int glued = secret.IndexOf('=', StringComparison.Ordinal);
            if (glued >= 0 && glued < secret.Length - 1)
            {
                message = message.Replace(secret[(glued + 1)..], Redacted, StringComparison.Ordinal);
            }
        }

        // A key inside a longer token (pasted twice, or glued to other text) is not a token of its own.
        return ApiKeyShape.RedactKeys(message);
    }

    /// <summary>The command as typed, for example <c>kyberware profile use</c>.</summary>
    /// <param name="result">The innermost command of the parse.</param>
    /// <returns>The command path, always starting with <c>kyberware</c>.</returns>
    private static string CommandPath(CommandResult result)
    {
        Stack<string> names = new();
        for (SymbolResult? current = result; current is not null; current = current.Parent)
        {
            if (current is CommandResult { Command: not RootCommand } command)
            {
                names.Push(command.Command.Name);
            }
        }

        names.Push("kyberware");
        return string.Join(' ', names);
    }

    /// <summary>Reads the informational version of the assembly and drops the build metadata.</summary>
    /// <returns>The product version.</returns>
    private static string ReadProductVersion()
    {
        string? informational = typeof(CliApplication).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (string.IsNullOrEmpty(informational))
        {
            return "0.0.0";
        }

        int metadata = informational.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? informational : informational[..metadata];
    }
}
