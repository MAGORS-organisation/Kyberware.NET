using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary><c>kyberware links templates list</c>: all templates, newest first, as the server lists them.</summary>
internal static class TemplateListCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "List the templates, newest first.";

    /// <summary>What the table shows when there is no template.</summary>
    public const string EmptyMessage = "There are no templates yet.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command list = new("list", Description);
        list.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
        return list;
    }

    /// <summary>Lists the templates.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        KyberwareApiClient api = await TemplateCommands.ConnectAsync(context, cancellationToken);
        IReadOnlyList<LinkTemplateResponse> templates = await new TemplateResolver(api).ListAsync(cancellationToken);

        IReadOnlyList<Column<LinkTemplateResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? TemplateColumns.Csv
            : TemplateColumns.Table(context.LocalTimeZone);
        context.Output.WriteList(templates, columns, EmptyMessage);
        return ExitCodes.Success;
    }
}
