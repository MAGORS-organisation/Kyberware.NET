using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics.CodeAnalysis;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Completion;

/// <summary>
/// Answers <c>[complete:v1]</c>: completes the command line that follows it and writes the answer
/// (<see cref="CompletionProtocol.Format"/>) to standard output in one write.
/// </summary>
/// <remarks>
/// <para>
/// The rest of the command line is the line to complete, not a command, so its parse errors are cleared and this action
/// runs instead of the usage error. Several arguments after the directive are joined with single spaces; none is the
/// empty line.
/// </para>
/// <para>
/// Errors go to standard error, which every script discards: exit 2 for a script of another protocol version, exit 1
/// for a failure inside the engine. They never repeat the line or a word of it, which can hold a key typed by mistake.
/// </para>
/// </remarks>
internal sealed class CompletionDirectiveAction : SynchronousCommandLineAction
{
    /// <summary>The message for a directive without the version this release speaks.</summary>
    internal const string VersionMessage = "This completion script was made for another version of the Kyberware CLI.";

    /// <summary>The hint for a directive without the version this release speaks.</summary>
    internal const string VersionHint = "Load the script of this version: `kyberware completion --help` shows how.";

    /// <summary>The message for a failure inside the engine.</summary>
    internal const string FailureMessage = "Completion failed inside the Kyberware CLI.";

    /// <summary>The hint for a failure inside the engine.</summary>
    internal const string FailureHint = "Complete the command by hand this time; `kyberware --help` lists the commands.";

    /// <summary>The directive this action belongs to.</summary>
    private readonly CompletionDirective _directive;

    /// <summary>The services, for the error output.</summary>
    private readonly CliServices _services;

    /// <summary>Creates the action of a directive.</summary>
    /// <param name="directive">The directive.</param>
    /// <param name="services">The services the errors are written with.</param>
    public CompletionDirectiveAction(CompletionDirective directive, CliServices services)
    {
        ArgumentNullException.ThrowIfNull(directive);
        ArgumentNullException.ThrowIfNull(services);

        _directive = directive;
        _services = services;
    }

    /// <summary>Always <see langword="true"/>: the words after the directive are a line to complete, not a command.</summary>
    public override bool ClearsParseErrors => true;

    /// <summary>Completes the line and writes the answer.</summary>
    /// <param name="parseResult">The parse of the whole command line, the directive included.</param>
    /// <returns>
    /// <see cref="ExitCodes.Success"/> with the answer (possibly empty) on standard output; <see cref="ExitCodes.Usage"/>
    /// when the directive is not exactly one <c>[complete:v1]</c>; <see cref="ExitCodes.ServerError"/> after a failure
    /// inside the engine. Nothing is written to standard output on a failure.
    /// </returns>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Any failure inside the engine is reported with the fixed text and exit code 1; a Tab never shows a stack trace.")]
    public override int Invoke(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        IReadOnlyList<string> values = parseResult.GetResult(_directive)?.Values ?? [];
        if (values.Count != 1 || !string.Equals(values[0], CompletionDirective.ProtocolVersion, StringComparison.Ordinal))
        {
            return Fail(parseResult, new CliError(VersionMessage, VersionHint, ExitCodes.Usage));
        }

        try
        {
            IEnumerable<string> words = parseResult.Tokens
                .Where(token => token.Type != TokenType.Directive)
                .Select(token => token.Value);
            string line = string.Join(' ', words);
            RootCommand root = (RootCommand)parseResult.RootCommandResult.Command;
            string answer = CompletionProtocol.Format(CompletionEngine.Complete(root, line, parseResult.Configuration));

            // One write after the whole answer is computed, so a failure leaves standard output empty.
            TextWriter output = parseResult.InvocationConfiguration.Output;
            output.Write(answer);
            output.Flush();
            return ExitCodes.Success;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail(parseResult, new CliError(FailureMessage, FailureHint, ExitCodes.ServerError));
        }
    }

    /// <summary>Reports an error on standard error, through a context built only for it.</summary>
    /// <param name="parseResult">The parse of the command line.</param>
    /// <param name="error">The error.</param>
    /// <returns>Its exit code.</returns>
    private int Fail(ParseResult parseResult, CliError error)
    {
        CliContext context = new(_services, parseResult);
        context.Output.Error(error, verbose: false, traceId: null);
        return error.ExitCode;
    }
}
