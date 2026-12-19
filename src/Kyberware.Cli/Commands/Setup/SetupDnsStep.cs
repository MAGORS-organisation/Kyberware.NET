using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// Step 2 of <c>kyberware setup</c>, the DNS check: for a domain that waits for its DNS ownership
/// record, shows the record and checks for it (once, then on request every 30 seconds for up to 10
/// minutes); for an active domain whose HTTPS check has not passed, offers the DNS, HTTPS and app
/// association checks. A domain that is switched off gets no HTTPS or association check: those fail
/// by design while the edge does not serve it.
/// </summary>
internal static class SetupDnsStep
{
    /// <summary>Runs the step.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C, also during a wait.</param>
    /// <returns>A task that completes when the step is done.</returns>
    /// <exception cref="CliException">
    /// The server sent a DNS record not in the Kyberware form (<see cref="DnsRecord.Untrusted"/>, exit code
    /// <see cref="ExitCodes.ServerError"/>), the key may not check domains, or the server could not be reached.
    /// </exception>
    /// <exception cref="KyberwareApiException">A check failed in a way that stops setup.</exception>
    public static async Task RunAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);

        if (wizard.Domain is not { } start)
        {
            return;
        }

        StatusItem item = SetupChecklist.DnsCheckItem(wizard.Current, wizard.Context.LocalTimeZone);
        if (item.State == StatusState.Ok)
        {
            wizard.WriteDone(item);
            return;
        }

        if (DomainState.Ownership(start) == OwnershipState.Pending)
        {
            await ProveOwnershipAsync(wizard, start, cancellationToken);
        }

        // A found record made the domain read again the one to decide on.
        DomainResponse domain = wizard.Domain ?? start;
        if (!domain.IsActive
            || string.Equals(DomainState.Normalize(domain.TlsStatus ?? string.Empty), DomainState.Ok, StringComparison.Ordinal))
        {
            return;
        }

        wizard.Output.Info(domain.Host + " must point at your Kyberware edge in DNS (an A, AAAA or CNAME record).");
        await CheckAssociationAsync(wizard, domain, SetupQuestions.CheckHttps(domain.Host), cancellationToken);
    }

    /// <summary>
    /// Asks whether to check a domain's DNS, HTTPS and app association files now; on yes runs the check
    /// once and prints its checklist and verdict, on no points to <c>kyberware domains verify</c>. A
    /// failed check is a warning: setup goes on.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain, which is active.</param>
    /// <param name="question">The question to ask.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the question was answered and the check, if any, ran.</returns>
    /// <exception cref="CliException">The key may not check domains, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused the check for another reason.</exception>
    internal static async Task CheckAssociationAsync(
        SetupWizard wizard,
        DomainResponse domain,
        string question,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(question);

        string host = domain.Host;
        if (!await wizard.Prompt.ConfirmAsync(question, true, cancellationToken))
        {
            wizard.Output.Info("Skipped. Check it later: `kyberware domains verify " + host + "`");
            return;
        }

        DomainVerificationResponse response = await DomainVerifier.CheckAssociationAsync(wizard.Api, domain, cancellationToken);
        VerificationSummary summary = VerificationReport.Write(wizard.Output, response, domain, wizard.Apps, wizard.Context.LocalTimeZone);
        if (summary.Ok)
        {
            wizard.Output.Success(host + " passed every check.");
            return;
        }

        wizard.Output.Warning(string.Create(
            CultureInfo.InvariantCulture,
            $"{host} failed {summary.Failed} of {summary.Total} checks. Fix what the checks name, then run `kyberware domains verify {host}`."));
    }

    /// <summary>
    /// Shows the DNS ownership record of a domain and checks for it on request: once, then, when it is
    /// not found yet and the user agrees, every 30 seconds for up to 10 minutes. A found record makes
    /// the domain read again (active) the domain the steps work on.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain, whose ownership is pending.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C, also during the wait.</param>
    /// <returns>A task that completes when the record was found or the user moved on.</returns>
    /// <exception cref="CliException">
    /// The record is not in the Kyberware form (<see cref="DnsRecord.Untrusted"/>), the key may not check
    /// domains, or the server could not be reached.
    /// </exception>
    private static async Task ProveOwnershipAsync(SetupWizard wizard, DomainResponse domain, CancellationToken cancellationToken)
    {
        DnsRecord record = DnsRecord.For(domain) ?? throw DnsRecord.Untrusted();
        string host = domain.Host;
        wizard.Output.Info("Prove that you own " + host + ": publish this DNS record at your DNS provider.");
        wizard.Output.WriteCopyable("DNS record", record.Rows());
        wizard.Output.Info(
            "If your DNS provider adds the domain by itself, enter only the part before your zone, for example _kyberware-verify.go"
                + " for go.example.com.");
        if (!domain.IsActive)
        {
            wizard.Output.Info("Until it is verified, another workspace can claim " + host + " after 24 hours (the server's default).");
        }

        OwnershipCheck? check = null;
        if (await wizard.Prompt.ConfirmAsync(SetupQuestions.CheckRecord, true, cancellationToken))
        {
            check = await DomainVerifier.CheckOwnershipAsync(
                wizard.Context,
                wizard.Api,
                wizard.DomainResolver,
                domain,
                waitUpTo: null,
                cancellationToken);
            if (!check.Verified)
            {
                wizard.Output.Warning(
                    "The record is not visible yet. DNS changes can take minutes, sometimes hours, and a check made before the record"
                        + " existed can be remembered for up to an hour.");
                if (await wizard.Prompt.ConfirmAsync(SetupQuestions.KeepChecking, true, cancellationToken))
                {
                    check = await DomainVerifier.CheckOwnershipAsync(
                        wizard.Context,
                        wizard.Api,
                        wizard.DomainResolver,
                        domain,
                        DomainVerifier.DefaultWait,
                        cancellationToken);
                    if (!check.Verified)
                    {
                        wizard.Output.Warning("The record was still not visible after 10 minutes.");
                    }
                }
            }
        }

        if (check is { Verified: true })
        {
            wizard.SetDomain(check.Domain);
            wizard.Output.Success("DNS ownership of " + check.Domain.Host + " verified. The domain is switched on.");
            return;
        }

        wizard.Output.Info(
            "Skipped. Run `kyberware domains verify " + host + "` once the record is visible"
                + (domain.IsActive ? "." : "; until then the domain answers no links."));
    }
}
