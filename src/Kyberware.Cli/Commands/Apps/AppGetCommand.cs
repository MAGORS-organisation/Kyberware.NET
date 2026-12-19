using System.CommandLine;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps get &lt;app&gt;</c>: one app with its details, the warnings the server has about it
/// and where its SDK keys are listed.
/// </summary>
/// <remarks>
/// JSON and YAML print the app as the server returned it, CSV one row with the columns of
/// <c>apps list</c>. The domain list only feeds the hosts of the table and the CSV row.
/// </remarks>
internal sealed class AppGetCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Show one app.";

    /// <summary>The <c>&lt;app&gt;</c> argument.</summary>
    private readonly Argument<string?> _app = AppArgument.Create();

    /// <summary>Builds <c>kyberware apps get</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AppGetCommand get = new();
        Command command = new("get", Description);
        command.Arguments.Add(get._app);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => get.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Shows the app.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_app) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        (AppResponse app, IReadOnlyList<AppResponse>? all) =
            await AppArgument.ResolveAsync(new AppResolver(api, AccessDenied.ReadApps), reference, cancellationToken);

        OutputFormat format = context.Output.Format;
        IReadOnlyList<DomainResponse>? domains = (format is OutputFormat.Table or OutputFormat.Csv) && AppColumns.DomainIds(app).Count > 0
            ? await new DomainResolver(api, AccessDenied.ReadDomains).TryListAsync(cancellationToken)
            : null;

        switch (format)
        {
            case OutputFormat.Table:
                context.Output.WriteDetails(app, AppDetailRows.For(app, domains, context.LocalTimeZone));
                break;
            case OutputFormat.Csv:
                context.Output.WriteList([app], AppColumns.Csv(domains));
                break;
            default:
                context.Output.WriteObject(app);
                break;
        }

        foreach (string warning in AppColumns.Warnings(app))
        {
            if (!string.IsNullOrWhiteSpace(warning))
            {
                context.Output.Warning(warning.Trim());
            }
        }

        if (format == OutputFormat.Table)
        {
            context.Output.Info("SDK keys: `kyberware apps sdk-keys list " + AppDisplay.Reference(app, all) + "`");
        }

        return ExitCodes.Success;
    }
}
