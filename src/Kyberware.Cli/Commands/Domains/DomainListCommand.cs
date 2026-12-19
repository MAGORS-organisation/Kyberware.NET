using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains list</c>: the domains of the workspace (<c>GET /api/v1/domains</c>), ordered by
/// host as the server lists them.
/// </summary>
/// <remarks>
/// The server does not keep the default domain exclusive, so the list warns, in every format, when
/// several domains are marked as default.
/// </remarks>
internal static class DomainListCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "List the domains of the workspace.";

    /// <summary>What the table shows when the workspace has no domain.</summary>
    public const string EmptyMessage = "There are no domains yet. Add one with `kyberware domains add <host>`.";

    /// <summary>Builds <c>kyberware domains list</c>.</summary>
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
    /// The warning for several default domains:
    /// <c>Several domains are marked as default: &lt;hosts&gt;. New links go to &lt;first&gt;. Keep one
    /// with `kyberware domains edit &lt;first&gt; --default`.</c>
    /// </summary>
    /// <param name="domains">The domains of the workspace.</param>
    /// <returns>The warning, or <see langword="null"/> when at most one domain is marked as default.</returns>
    internal static string? SeveralDefaultsWarning(IReadOnlyList<DomainResponse> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);

        List<string> hosts = domains.Where(domain => domain.IsDefault).Select(domain => domain.Host).ToList();
        if (hosts.Count < 2)
        {
            return null;
        }

        return "Several domains are marked as default: " + string.Join(", ", hosts) + ". New links go to " + hosts[0]
            + ". Keep one with `kyberware domains edit " + hosts[0] + " --default`.";
    }

    /// <summary>Lists the domains.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        IReadOnlyList<DomainResponse> domains = await new DomainResolver(api, AccessDenied.ReadDomains).ListAsync(cancellationToken);

        IReadOnlyList<Column<DomainResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? DomainColumns.Csv()
            : DomainColumns.Table(context.LocalTimeZone);
        context.Output.WriteList(domains, columns, EmptyMessage);

        if (context.Output.Format == OutputFormat.Table && domains.Count > 0)
        {
            context.Output.Info(Footer(domains));
        }

        if (SeveralDefaultsWarning(domains) is { } warning)
        {
            context.Output.Warning(warning);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; domains · details: kyberware domains get &lt;first host&gt; ·
    /// for scripts: --json</c>.
    /// </summary>
    /// <param name="domains">The listed domains; at least one.</param>
    /// <returns>The line.</returns>
    private static string Footer(IReadOnlyList<DomainResponse> domains)
    {
        string count = domains.Count == 1 ? "1 domain" : domains.Count.ToString(CultureInfo.InvariantCulture) + " domains";
        return count + " · details: kyberware domains get " + domains[0].Host + " · for scripts: --json";
    }
}
