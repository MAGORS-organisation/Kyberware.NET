using System.CommandLine;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// <c>kyberware links rules show &lt;link&gt;</c>: the routing rules of a link, as a table, or as the
/// rules document in JSON and YAML, which <c>links rules edit --file</c> applies as it is.
/// </summary>
internal static class RuleShowCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Show the routing rules of a link.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> link = LinkOptionFactory.LinkArgument();
        Option<string?> domain = LinkOptionFactory.Domain(LinkOptionFactory.LinkDomainDescription);

        Command show = new("show", Description);
        show.Arguments.Add(link);
        show.Options.Add(domain);
        show.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(link);
            string? domainValue = parse.GetValue(domain);
            return CommandRunner.RunAsync(context, token => RunAsync(context, reference, domainValue, token), cancellationToken);
        });
        return show;
    }

    /// <summary>Shows the rules.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The <c>&lt;link&gt;</c> argument.</param>
    /// <param name="domain">The value of <c>--domain</c>, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string? reference, string? domain, CancellationToken cancellationToken)
    {
        ResolvedLink resolved = (await RuleCommands.ResolveAsync(context, reference, domain, cancellationToken)).Resolved;
        LinkResponse link = resolved.Link;

        switch (context.Output.Format)
        {
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                // The document without header comments, so the output can be applied with --file.
                context.Output.WriteObject(RulesYaml.ToDocumentElement(link.RoutingRules));
                break;

            case OutputFormat.Csv:
                context.Output.WriteList(RuleRow.From(link.RoutingRules), RuleRow.CsvColumns);
                break;

            default:
                context.Output.Info(
                    "Routing rules of " + LinkDisplay.ShortLink(link) + ", version " + RuleCommands.Number(link.Version)
                        + ". The first rule that matches wins.");
                context.Output.WriteList(RuleRow.From(link.RoutingRules), RuleRow.TableColumns, "The link has no routing rules.");
                break;
        }

        return ExitCodes.Success;
    }
}
