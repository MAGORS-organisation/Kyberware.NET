using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains verify &lt;domain&gt;</c>: checks the DNS ownership record of a domain while
/// that is pending (<c>POST …/verify-ownership</c>, with <c>--wait</c> every 30 seconds), then its DNS,
/// HTTPS and app association files (<c>POST …/verify</c>).
/// </summary>
/// <remarks>
/// <para>
/// The ownership check runs only for a domain that carries the TXT record and is not verified, and never
/// for a record that is not in the Kyberware form. A missing record on a domain that is switched off, or
/// after <c>--wait</c>, ends the command with exit code 5 and skips the association checks; on an active
/// domain it only warns, and the association checks decide.
/// </para>
/// <para>
/// The association checks run once (device caches make waiting on them pointless). The command exits 5
/// when a check failed; warnings are tolerated. In JSON and YAML it prints a
/// <see cref="DomainVerifyResult"/>, in CSV one row per check, the ownership check first.
/// </para>
/// </remarks>
internal sealed class DomainVerifyCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Check the DNS ownership record, HTTPS and the app association files of a domain.";

    /// <summary>What the help of the command adds: where the two association files are.</summary>
    public const string FilesNote =
        "Apple file is /.well-known/apple-app-site-association and Android file is /.well-known/assetlinks.json on the domain.";

    /// <summary>The shortest <c>--timeout</c>.</summary>
    private static readonly TimeSpan MinimumTimeout = TimeSpan.FromMinutes(1);

    /// <summary>The longest <c>--timeout</c>.</summary>
    private static readonly TimeSpan MaximumTimeout = TimeSpan.FromHours(24);

    /// <summary>The CSV columns: <c>check,status,codes,detail</c>, as the server sent them, the codes joined with <c>;</c>.</summary>
    private static readonly IReadOnlyList<Column<VerificationCheckResult>> CsvColumns =
    [
        new("check", check => check.Kind),
        new("status", check => check.Status),
        new("codes", check => string.Join(';', check.Codes ?? [])),
        new("detail", check => check.Detail),
    ];

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    private readonly Argument<string?> _domain = DomainArgument.Create();

    /// <summary><c>--wait</c>.</summary>
    private readonly Option<bool> _wait = new("--wait")
    {
        Description = "Keep checking for the DNS ownership record every 30 seconds until it is found.",
    };

    /// <summary><c>--timeout &lt;duration&gt;</c>.</summary>
    private readonly Option<string?> _timeout = new("--timeout")
    {
        Description = "How long --wait keeps checking, for example 30m or 2h: 1 minute to 24 hours. Default: 10m.",
        HelpName = "duration",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Builds <c>kyberware domains verify</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainVerifyCommand verify = new();
        Command command = new("verify", Description + " " + FilesNote);
        command.Arguments.Add(verify._domain);
        command.Options.Add(verify._wait);
        command.Options.Add(verify._timeout);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => verify.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Checks the domain.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_domain) ?? string.Empty;
        bool wait = context.Parse.GetValue(_wait);
        string? timeoutText = context.Parse.GetValue(_timeout);

        // Every check before any request.
        if (timeoutText is not null && !wait)
        {
            throw new CliException("--timeout needs --wait.", ExitCodes.Usage);
        }

        TimeSpan timeout = timeoutText is null
            ? DomainVerifier.DefaultWait
            : DurationArgument.Parse(timeoutText, "--timeout", MinimumTimeout, MaximumTimeout);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver resolver = new(api, AccessDenied.ChangeDomains);
        DomainResponse domain = await resolver.ResolveAsync(reference, cancellationToken);
        string host = domain.Host;

        DomainVerificationResponse? ownership = null;
        OwnershipState state = DomainState.Ownership(domain);
        if (state == OwnershipState.Pending)
        {
            DnsRecord record = DnsRecord.For(domain) ?? throw DnsRecord.Untrusted();
            TimeSpan? waitUpTo = wait ? timeout : null;
            OwnershipCheck check = await CheckOwnershipAsync(context, api, resolver, domain, waitUpTo, cancellationToken);
            ownership = check.Last;
            if (check.Verified)
            {
                domain = check.Domain;
                context.Output.Success("DNS ownership of " + host + " verified. The domain is switched on.");
            }
            else if (!domain.IsActive || wait)
            {
                context.Output.WriteCopyable("DNS record", record.Rows());
                WriteDocument(context.Output, domain, ok: false, ownership, association: null);
                throw wait
                    ? new CliException(
                        "The TXT record for " + host + " was still not found after " + DurationArgument.Format(timeout) + ".",
                        ExitCodes.InvalidData,
                        "Check the record at your DNS provider: the name (a provider that adds the domain by itself needs only the "
                            + "part before your zone), the type TXT and the whole value. Then run `kyberware domains verify " + host
                            + "` again.")
                    : new CliException(
                        "The TXT record for " + host + " was not found.",
                        ExitCodes.InvalidData,
                        // A fixed example, as in setup: where the zone starts depends on the public suffix
                        // (example.com, but shop.co.uk), which the CLI cannot tell from the host.
                        "Publish the record above at your DNS provider; if it adds the domain by itself, enter only the part before "
                            + "your zone, for example _kyberware-verify.go for go.example.com. DNS changes can take minutes, sometimes "
                            + "hours; run `kyberware domains verify " + host + "` again, or add --wait to keep checking.");
            }
            else
            {
                context.Output.WriteCopyable("DNS record", record.Rows());
                context.Output.Warning(
                    "The TXT record for " + host + " was not found. " + host + " keeps serving links, but once switched off it "
                        + "cannot be switched on again until the record is verified.");
                context.Output.Info("Publish the record above, then run `kyberware domains verify " + host + "` again.");
                context.Output.Info(DomainGetCommand.ClaimNote(domain));
            }
        }
        else if (wait)
        {
            context.Output.Info(state == OwnershipState.NotRequired
                ? host + " needs no TXT record on this server, so there is nothing to wait for."
                : "The DNS ownership of " + host + " is already verified, so there is nothing to wait for.");
        }

        if (!domain.IsActive)
        {
            context.Output.Warning(
                host + " is switched off, so the edge serves no app association files and the Apple and Android checks fail "
                    + "while apps are paired with it. Switch it on with `kyberware domains edit " + host + " --activate`.");
        }

        DomainVerificationResponse association = await DomainVerifier.CheckAssociationAsync(api, domain, cancellationToken);
        IReadOnlyList<AppResponse>? apps = context.Output.Format == OutputFormat.Table
            ? await new AppResolver(api, AccessDenied.ChangeDomains).TryListAsync(cancellationToken)
            : null;
        VerificationSummary summary = VerificationReport.Write(context.Output, association, domain, apps, context.LocalTimeZone);
        WriteDocument(context.Output, domain, summary.Ok, ownership, association);

        if (!summary.Ok)
        {
            throw new CliException(
                host + " failed " + summary.Failed.ToString(CultureInfo.InvariantCulture) + " of "
                    + summary.Total.ToString(CultureInfo.InvariantCulture) + " checks.",
                ExitCodes.InvalidData,
                "Fix what the checks above name, then run `kyberware domains verify " + host + "` again. "
                    + "`kyberware domains history " + host + "` shows since when.");
        }

        context.Output.Success(summary.Warnings switch
        {
            0 => host + " passed every check.",
            1 => host + " passed every check, with 1 warning.",
            _ => host + " passed every check, with " + summary.Warnings.ToString(CultureInfo.InvariantCulture) + " warnings.",
        });
        return ExitCodes.Success;
    }

    /// <summary>
    /// Runs the DNS ownership check; Ctrl+C during a wait ends it with <c>The check was stopped.</c> and
    /// exit code <see cref="ExitCodes.Cancelled"/>.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="resolver">Reads the domain again after a match.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="waitUpTo">How long to keep checking, or <see langword="null"/> for one check.</param>
    /// <param name="cancellationToken">Cancels the checks and the waits.</param>
    /// <returns>The outcome of the check.</returns>
    private static async Task<OwnershipCheck> CheckOwnershipAsync(
        CliContext context,
        KyberwareApiClient api,
        DomainResolver resolver,
        DomainResponse domain,
        TimeSpan? waitUpTo,
        CancellationToken cancellationToken)
    {
        try
        {
            return await DomainVerifier.CheckOwnershipAsync(context, api, resolver, domain, waitUpTo, cancellationToken);
        }
        catch (OperationCanceledException ex) when (waitUpTo is not null && cancellationToken.IsCancellationRequested)
        {
            throw new CliException(
                "The check was stopped.",
                ExitCodes.Cancelled,
                "Run `kyberware domains verify " + domain.Host + " --wait` again.",
                ex);
        }
    }

    /// <summary>
    /// Writes the document of a machine format: a <see cref="DomainVerifyResult"/> in JSON and YAML; in
    /// CSV <c>check,status,codes,detail</c>, one row per check, the ownership check first. Writes nothing
    /// in the table format, whose checklist was printed.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="ok">Whether the command exits 0.</param>
    /// <param name="ownership">The answer of the ownership check, or <see langword="null"/> when it did not run.</param>
    /// <param name="association">The answer of the association checks, or <see langword="null"/> when they did not run.</param>
    private static void WriteDocument(
        IOutputWriter output,
        DomainResponse domain,
        bool ok,
        DomainVerificationResponse? ownership,
        DomainVerificationResponse? association)
    {
        switch (output.Format)
        {
            case OutputFormat.Json:
            case OutputFormat.Yaml:
                output.WriteObject(new DomainVerifyResult(domain.Id, domain.Host, ok, ownership, association));
                break;
            case OutputFormat.Csv:
                List<VerificationCheckResult> checks = [.. ChecksOf(ownership), .. ChecksOf(association)];
                output.WriteList(checks, CsvColumns);
                break;
            default:
                break;
        }
    }

    /// <summary>The checks of an answer, without entries the server left empty.</summary>
    /// <param name="response">The answer, or <see langword="null"/>.</param>
    /// <returns>The checks in the server's order; none for <see langword="null"/>.</returns>
    private static IEnumerable<VerificationCheckResult> ChecksOf(DomainVerificationResponse? response) =>
        (response?.Checks ?? []).OfType<VerificationCheckResult>();
}
