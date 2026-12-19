using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// <c>kyberware apps list</c>: the registered apps, by platform and then bundle id as the server lists
/// them (<c>GET /api/v1/apps</c>), with the hosts of the domains each is paired with.
/// </summary>
/// <remarks>
/// The domain list only feeds the hosts: a key that may not read it sees the number of domains of each
/// app instead, and the list is not read when no app is paired or the format does not show hosts.
/// </remarks>
internal static class AppListCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the registered apps.";

    /// <summary>What the table shows when no app is registered.</summary>
    public const string EmptyMessage = "There are no apps yet. Add one with `kyberware apps add ios <bundle-id> --team-id <team-id>`.";

    /// <summary>Builds <c>kyberware apps list</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Command command = new("list", Description);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; apps · details: kyberware apps get &lt;ref of the first&gt; ·
    /// for scripts: --json</c> (<c>1 app · …</c>).
    /// </summary>
    /// <param name="apps">The listed apps; at least one.</param>
    /// <returns>The line.</returns>
    internal static string Footer(IReadOnlyList<AppResponse> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);

        string count = apps.Count == 1 ? "1 app" : apps.Count.ToString(CultureInfo.InvariantCulture) + " apps";
        return count + " · details: kyberware apps get " + AppDisplay.Reference(apps[0], apps) + " · for scripts: --json";
    }

    /// <summary>Lists the apps.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        IReadOnlyList<AppResponse> apps = await new AppResolver(api, AccessDenied.ReadApps).ListAsync(cancellationToken);

        OutputFormat format = context.Output.Format;
        bool showsHosts = format is OutputFormat.Table or OutputFormat.Csv;
        IReadOnlyList<DomainResponse>? domains = showsHosts && apps.Any(app => AppColumns.DomainIds(app).Count > 0)
            ? await new DomainResolver(api, AccessDenied.ReadDomains).TryListAsync(cancellationToken)
            : null;

        IReadOnlyList<Column<AppResponse>> columns = format == OutputFormat.Csv
            ? AppColumns.Csv(domains)
            : AppColumns.Table(domains, context.LocalTimeZone);
        context.Output.WriteList(apps, columns, EmptyMessage);

        foreach (AppResponse app in apps)
        {
            foreach (string warning in AppColumns.Warnings(app))
            {
                if (!string.IsNullOrWhiteSpace(warning))
                {
                    context.Output.Warning(AppDisplay.Title(app) + ": " + warning.Trim());
                }
            }
        }

        if (format == OutputFormat.Table && apps.Count > 0)
        {
            context.Output.Info(Footer(apps));
        }

        return ExitCodes.Success;
    }
}
