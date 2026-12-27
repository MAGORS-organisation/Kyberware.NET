using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules edit &lt;link&gt;</c>: edits the routing rules as YAML, in the user's editor
/// (<see cref="RulesEditSession"/>) or from a file given with <c>--file</c>.
/// </summary>
/// <remarks>
/// The rules are checked locally (the server's own validation and the lint for values that never
/// match) before they are sent, and a refusal by the server is shown the same way. Neither mode
/// retries a write conflict: the rules were written by a person, who decides.
/// </remarks>
internal static class RuleEditCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Edit the routing rules of a link as YAML in your editor.";

    /// <summary>The change note when <c>--note</c> is not given.</summary>
    public const string DefaultNote = "Routing rules edited through the CLI.";

    /// <summary>
    /// The largest file read, in bytes: the rules document may hold 1 MiB of UTF-8, which takes up to
    /// four times as many bytes in UTF-32; <see cref="RulesYaml.Read(string)"/> applies the 1 MiB limit.
    /// </summary>
    internal const long MaxFileBytes = 4L * RulesYaml.MaxDocumentBytes;

    /// <summary>What a rules file read from <c>-</c> is called in messages.</summary>
    private const string StandardInputName = "standard input";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> link = LinkOptionFactory.LinkArgument();
        Option<string?> domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);
        Option<string?> file = new("--file")
        {
            Description = "Apply the rules in this YAML or JSON file without opening an editor, for example the output of "
                + "`kyberware links rules show <link> --output yaml`; - reads standard input. " + LocalFiles.StandardStreamHelp,
            HelpName = "path|-",
            Arity = ArgumentArity.ExactlyOne,
        };
        Option<string?> note = LinkOptionFactory.Note();
        note.Description = "A note stored with this change in the link's version history. Default: \"" + DefaultNote + "\"";

        Command edit = new("edit", Description);
        edit.Arguments.Add(link);
        edit.Options.Add(domain);
        edit.Options.Add(file);
        edit.Options.Add(note);
        edit.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(link);
            string? domainValue = parse.GetValue(domain);
            string? path = parse.GetValue(file);
            string? noteValue = parse.GetValue(note);
            return CommandRunner.RunAsync(
                context,
                token => RunAsync(context, reference, domainValue, path, noteValue, token),
                cancellationToken);
        });
        return edit;
    }

    /// <summary>Edits the rules in the editor, or applies a file.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="path">The value of <c>--file</c>, or <see langword="null"/> for the editor.</param>
    /// <param name="note">The value of <c>--note</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        string? reference,
        string? domain,
        string? path,
        string? note,
        CancellationToken cancellationToken)
    {
        if (path is not null && string.IsNullOrWhiteSpace(path))
        {
            throw new CliException("Name the file with --file <path>, or - for standard input.", ExitCodes.Usage);
        }

        (KyberwareApiClient api, ResolvedLink resolved, string hintReference) =
            await RuleCommands.ResolveAsync(context, reference, domain, cancellationToken);
        string changeNote = string.IsNullOrWhiteSpace(note) ? DefaultNote : note.Trim();

        if (path is not null)
        {
            return await ApplyFileAsync(context, api, resolved.Link, path, changeNote, hintReference, cancellationToken);
        }

        if (!context.Environment.IsInteractive)
        {
            throw new CliException(
                "Editing rules needs a terminal for the editor.",
                ExitCodes.Usage,
                "Use `kyberware links rules show " + hintReference + " --output yaml > rules.yaml`, edit the file, then `kyberware links rules edit "
                    + hintReference + " --file rules.yaml`.");
        }

        return await RulesEditSession.RunAsync(context, api, resolved.Link, hintReference, changeNote, cancellationToken);
    }

    /// <summary>
    /// Applies a rules file: read, check with the lint on every rule, then send, unless the rules equal
    /// the link's, so a script may apply the same file on every run.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="link">The link as resolved.</param>
    /// <param name="path">The file as typed, or <c>-</c> for standard input.</param>
    /// <param name="note">The change note.</param>
    /// <param name="reference">The reference hints repeat.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliException">
    /// The file cannot be read, or its rules are not valid, locally or for the server
    /// (<c>The rules in &lt;file&gt; are not valid:</c> and the problems with the file's line numbers,
    /// exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    private static async Task<int> ApplyFileAsync(
        CliContext context,
        KyberwareApiClient api,
        LinkResponse link,
        string path,
        string note,
        string reference,
        CancellationToken cancellationToken)
    {
        string displayName = string.Equals(path, LocalFiles.StandardStream, StringComparison.Ordinal) ? StandardInputName : path;
        string introduction = "The rules in " + displayName + " are not valid:";

        string text = await LocalFiles.ReadTextAsync(path, context.OpenStandardInput, MaxFileBytes, cancellationToken);
        RulesParseResult parsed = RulesYaml.Read(text);
        if (parsed.Problems.Count > 0)
        {
            throw RuleCommands.Invalid(introduction, parsed.Problems, null, null, null);
        }

        IReadOnlyList<RoutingRule> rules = parsed.Rules ?? [];
        IReadOnlyList<RuleProblem> problems = RulesValidator.Validate(rules, null, parsed.SourceMap);
        List<RuleProblem> blocking = RuleCommands.Blocking(problems);
        if (blocking.Count > 0)
        {
            throw RuleCommands.Invalid(introduction, blocking, rules, null, null);
        }

        RuleCommands.PrintAdvice(context, problems, rules);
        if (RuleEquality.Same(rules, link.RoutingRules))
        {
            context.Output.Info("The rules did not change, so nothing was saved.");
            RuleCommands.WriteLink(context, link);
            return ExitCodes.Success;
        }

        LinkUpdate update;
        try
        {
            update = await LinkUpdater.PatchAsync(
                context,
                api,
                link,
                _ => new UpdateLinkRequest { RoutingRules = Change.IfNotNull(rules), ChangeNote = note },
                readModifyWrite: false,
                retryOnConflict: false,
                reference,
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.Problem is { } problem && ServerRuleErrors.IsRuleProblem(ex))
        {
            throw RuleCommands.Invalid(introduction, ServerRuleErrors.FromProblem(problem, parsed.SourceMap), rules, null, ex);
        }
        catch (KyberwareApiException ex) when (ServerRuleErrors.TargetHint(ex, reference) is not null)
        {
            throw RuleCommands.TargetRefused(ex, reference);
        }

        RuleCommands.ReportSaved(context, update, reference);
        return ExitCodes.Success;
    }
}
