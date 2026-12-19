using System.CommandLine;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary><c>kyberware links templates list</c>: the templates, newest first, as the server lists them.</summary>
internal static class TemplateListCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "List the templates, newest first.";

    /// <summary>What the table shows when there is no template.</summary>
    public const string EmptyMessage = "There are no templates yet.";

    /// <summary>The warning when the server may have left older templates out.</summary>
    public const string LimitWarning = "The server lists only the 200 newest templates.";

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
        PagedResponse<LinkTemplateResponse> page =
            await api.GetAsync<PagedResponse<LinkTemplateResponse>>(LinkApi.Templates, null, cancellationToken);

        IReadOnlyList<Column<LinkTemplateResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? TemplateColumns.Csv
            : TemplateColumns.Table(context.LocalTimeZone);
        context.Output.WriteList(page.Items, columns, EmptyMessage);

        // The server returns at most the 200 newest templates and counts only those, so a full list
        // may leave older ones out.
        if (Math.Max(page.Total ?? 0, page.Items.Count) >= TemplateResolver.ListLimit)
        {
            context.Output.Warning(LimitWarning);
        }

        return ExitCodes.Success;
    }
}
