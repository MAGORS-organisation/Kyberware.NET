using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// <c>kyberware links templates</c>: the templates (campaigns) that prefill new links, and what its
/// commands share: the <c>&lt;template&gt;</c> argument, the sign-in, the rules file and the
/// document the machine formats print.
/// </summary>
internal static class TemplateCommands
{
    /// <summary>The description of <c>kyberware links templates</c> in help.</summary>
    public const string Description = "Manage the templates that prefill new links (campaigns).";

    /// <summary>The description of every <c>&lt;template&gt;</c> argument.</summary>
    public const string TemplateDescription = "The template: its name or id.";

    /// <summary>
    /// The largest rules file read, in bytes. The rules document itself may hold at most
    /// <see cref="RulesYaml.MaxDocumentBytes"/> of UTF-8 text, which <see cref="RulesYaml"/> checks; the
    /// file may be larger in UTF-16 or UTF-32.
    /// </summary>
    internal const long RulesFileMaxBytes = 4L * RulesYaml.MaxDocumentBytes;

    /// <summary>How a rules file read from standard input is named in messages.</summary>
    internal const string StandardInputName = "standard input";

    /// <summary>Builds <c>kyberware links templates</c> with its commands in help order.</summary>
    /// <param name="services">The services the commands run with.</param>
    /// <returns>The command group.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command templates = new("templates", Description);
        templates.Subcommands.Add(TemplateListCommand.Create(services));
        templates.Subcommands.Add(TemplateGetCommand.Create(services));
        templates.Subcommands.Add(TemplateCreateCommand.Create(services));
        templates.Subcommands.Add(TemplateEditCommand.Create(services));
        templates.Subcommands.Add(TemplateDeleteCommand.Create(services));
        return templates;
    }

    /// <summary>The <c>&lt;template&gt;</c> argument.</summary>
    /// <returns>A new argument.</returns>
    public static Argument<string> TemplateArgument() =>
        new("template")
        {
            Description = TemplateDescription,
        };

    /// <summary>Resolves the profile and creates the API client of a template command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels reading the profile.</param>
    /// <returns>The API client.</returns>
    /// <exception cref="CliException">The user is not signed in.</exception>
    public static async Task<KyberwareApiClient> ConnectAsync(CliContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        return context.CreateApiClient(profile);
    }

    /// <summary>
    /// Reads and checks the rules of <c>--rules-file</c> (with the lint on every rule; an empty file or
    /// list means no rules) and prints the advice as warnings.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="path">The path as given, <c>-</c> for standard input, or <see langword="null"/> when the option was not given.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The rules, or <see langword="null"/> when <paramref name="path"/> is.</returns>
    /// <exception cref="CliException">
    /// The file cannot be read (exit code <see cref="ExitCodes.Usage"/>), or is not valid text or not
    /// valid rules (exit code <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static async Task<IReadOnlyList<RoutingRule>?> ReadRulesFileAsync(
        CliContext context,
        string? path,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (path is null)
        {
            return null;
        }

        string text = await LocalFiles.ReadTextAsync(path, context.OpenStandardInput, RulesFileMaxBytes, cancellationToken);
        string displayName = string.Equals(path, LocalFiles.StandardStream, StringComparison.Ordinal) ? StandardInputName : path;
        RulesFileResult result = RulesFile.ParseOrThrow(text, displayName, allowEmpty: true);
        foreach (RuleProblem advice in RuleProblemFormatter.Sort(result.Advice))
        {
            context.Output.Warning(RuleProblemFormatter.Format(advice, result.Rules));
        }

        return result.Rules;
    }

    /// <summary>
    /// Writes a template that a command created or changed in the machine formats: the
    /// <see cref="LinkTemplateResponse"/> in JSON and YAML, one row with the list columns in CSV.
    /// Writes nothing in the table format, where the status lines say what happened.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="template">The template.</param>
    public static void WriteResult(CliContext context, LinkTemplateResponse template)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(template);

        switch (context.Output.Format)
        {
            case OutputFormat.Csv:
                WriteCsvRow(context, template);
                break;
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                context.Output.WriteObject(template);
                break;
            default:
                break;
        }
    }

    /// <summary>Writes one template as a CSV row with the list columns.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="template">The template.</param>
    public static void WriteCsvRow(CliContext context, LinkTemplateResponse template)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(template);

        LinkTemplateResponse[] rows = [template];
        context.Output.WriteList(rows, TemplateColumns.Csv);
    }

    /// <summary>A template name as a command-line argument in a hint: in double quotes when it holds white space.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The argument, for example <c>Autumn</c> or <c>"Autumn sale"</c>.</returns>
    public static string NameArgument(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Any(char.IsWhiteSpace) ? "\"" + name + "\"" : name;
    }
}
