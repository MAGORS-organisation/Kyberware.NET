using System.CommandLine;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains get &lt;domain&gt;</c>: one domain with its status, its DNS ownership record
/// while that is pending, its last checks and the apps paired with it.
/// </summary>
/// <remarks>
/// The table names the paired apps from <c>GET /api/v1/apps</c>; a key that may not read apps sees
/// <c>not visible to this key</c>. JSON and YAML print the domain as the server returned it, CSV one row
/// with the columns of <c>domains list</c>. The warnings (a DNS record not in the Kyberware form, a
/// switched-off domain) go to standard error in every format; the next steps (the DNS record, a domain
/// not checked yet, a failed check) only follow the table.
/// </remarks>
internal sealed class DomainGetCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Show one domain: its status, DNS record and last checks.";

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    private readonly Argument<string?> _domain = DomainArgument.Create();

    /// <summary>Builds <c>kyberware domains get</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainGetCommand get = new();
        Command command = new("get", Description);
        command.Arguments.Add(get._domain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => get.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>The information line that names the check after the DNS record is published.</summary>
    /// <param name="host">The host.</param>
    /// <returns><c>Then run: `kyberware domains verify &lt;host&gt;`</c>.</returns>
    internal static string ThenVerify(string host) => "Then run: `kyberware domains verify " + host + "`";

    /// <summary>The information line about another workspace taking the host of a domain whose DNS record was not found yet.</summary>
    /// <param name="domain">The domain. Without a DNS record, nobody can take the host of an active one.</param>
    /// <returns>The line.</returns>
    internal static string ClaimNote(DomainResponse domain) =>
        "Until it is verified, another workspace can take " + domain.Host
            + (domain.IsActive
                ? " with a DNS record of its own, also while the domain is on."
                : ": at any time with a DNS record of its own, or without one after"
                    + " 24 hours (the server's default) while the domain has no links and no apps, and no visitor used it.");

    /// <summary>Shows the domain.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_domain) ?? string.Empty;

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResponse domain = await new DomainResolver(api, AccessDenied.ReadDomains).ResolveAsync(reference, cancellationToken);
        bool table = context.Output.Format == OutputFormat.Table;
        string host = domain.Host;

        if (table)
        {
            // Read before anything is written, so a failed read leaves no half output.
            IReadOnlyList<AppResponse>? apps = await new AppResolver(api, AccessDenied.ReadDomains).TryListAsync(cancellationToken);
            context.Output.WriteDetails(domain, DomainDetailRows.For(domain, apps, context.LocalTimeZone));
        }
        else
        {
            DomainColumns.WriteDocument(context.Output, domain);
        }

        bool pending = DomainState.Ownership(domain) == OwnershipState.Pending;
        bool neverChecked = string.Equals(
            DomainState.Normalize(domain.TlsStatus ?? string.Empty),
            DomainState.Pending,
            StringComparison.Ordinal);
        if (pending && DnsRecord.For(domain) is { } record)
        {
            if (table)
            {
                context.Output.WriteCopyable("DNS record", record.Rows());
                context.Output.Info(ThenVerify(host));
                context.Output.Info(ClaimNote(domain));
            }
        }
        else if (pending)
        {
            context.Output.Warning(DnsRecord.UntrustedMessage + " " + DnsRecord.UntrustedHint);
        }
        else if (table && neverChecked)
        {
            context.Output.Info("Not checked yet: `kyberware domains verify " + host + "`");
        }
        else if (table && DomainState.HasFailedCheck(domain))
        {
            context.Output.Info("A check failed: `kyberware domains verify " + host + "` shows what to fix.");
        }

        if (!domain.IsActive && !pending)
        {
            context.Output.Warning(
                host + " is switched off, so the edge answers 404 for its links and serves no app association files. "
                    + "Switch it on with `kyberware domains edit " + host + " --activate`.");
        }

        return ExitCodes.Success;
    }
}
