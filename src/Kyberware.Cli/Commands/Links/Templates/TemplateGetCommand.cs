using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// <c>kyberware links templates get &lt;template&gt;</c>: one template with its values and the routing
/// rules it gives to links that bring none of their own.
/// </summary>
internal static class TemplateGetCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Show one template.";

    /// <summary>The heading of the section that describes the routing rules.</summary>
    public const string RoutingHeading = "Routing";

    /// <summary>The line of the routing section when the template has no rules.</summary>
    public const string NoRules = "No rules: links created from it get their own or the default rule.";

    /// <summary>The routing section of a template without rules.</summary>
    private static readonly string[] NoRulesLines = [NoRules];

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string> template = TemplateCommands.TemplateArgument();
        Command get = new("get", Description);
        get.Arguments.Add(template);
        get.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            string? reference = parse.GetValue(template);
            return CommandRunner.RunAsync(context, token => RunAsync(context, reference, token), cancellationToken);
        });
        return get;
    }

    /// <summary>
    /// Writes a template: a label/value block and the <c>Routing</c> section in a table, the
    /// <see cref="LinkTemplateResponse"/> in JSON and YAML, one row with the list columns in CSV.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="template">The template.</param>
    public static void Write(CliContext context, LinkTemplateResponse template)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(template);

        if (context.Output.Format == OutputFormat.Csv)
        {
            TemplateCommands.WriteCsvRow(context, template);
            return;
        }

        context.Output.WriteDetails(template, DetailRows(template, context.LocalTimeZone));
        if (context.IsMachineFormat)
        {
            // The section is a table's only; the server does not check template rules, so they are
            // described only where they are shown.
            return;
        }

        context.Output.WriteSectionLines(
            RoutingHeading,
            template.RoutingRules.Count == 0 ? NoRulesLines : RuleDescriber.Describe(template.RoutingRules));
    }

    /// <summary>
    /// The label/value rows of a template: <c>Name</c>, <c>ID</c>, <c>Target URL</c>,
    /// <c>Deep link path</c>, <c>Tags</c>, <c>UTM</c>, <c>Open Graph</c> and <c>Created</c>.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The rows; an absent value is <see langword="null"/>.</returns>
    public static IReadOnlyList<(string Label, string? Value)> DetailRows(LinkTemplateResponse template, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            ("Name", template.Name),
            ("ID", TemplateColumns.Id(template)),
            ("Target URL", TemplateColumns.Present(template.TargetUrl)),
            ("Deep link path", TemplateColumns.Present(template.DeeplinkPath)),
            ("Tags", TemplateColumns.Tags(template.Tags)),
            ("UTM", TemplateColumns.Utm(template.Utm)),
            ("Open Graph", TemplateColumns.OpenGraph(template.Og)),
            ("Created", DisplayFormat.Timestamp(template.CreatedAt, zone)),
        ];
    }

    /// <summary>Shows a template.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="reference">The template's name or id.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, string? reference, CancellationToken cancellationToken)
    {
        KyberwareApiClient api = await TemplateCommands.ConnectAsync(context, cancellationToken);
        LinkTemplateResponse template = await new TemplateResolver(api).ResolveAsync(reference ?? string.Empty, cancellationToken);
        Write(context, template);
        return ExitCodes.Success;
    }
}
