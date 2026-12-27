using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Overview;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// Step 1 of <c>kyberware setup</c>, the domain: adds the first domain, which becomes the default;
/// makes one the default when several exist and none is; offers to switch on a domain that is
/// switched off (one that waits for its DNS ownership record is left to the DNS step).
/// </summary>
internal static class SetupDomainStep
{
    /// <summary>Runs the step.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the step is done.</returns>
    /// <exception cref="CliException">The key may not change domains, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">A write failed in a way that stops setup.</exception>
    public static async Task RunAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);

        bool acted = false;
        if (wizard.Domains.Count == 0)
        {
            await AddAsync(wizard, cancellationToken);
            acted = true;
        }
        else if (wizard.Domains.Count > 1 && DomainState.DefaultOf(wizard.Domains) is null)
        {
            await ChooseDefaultAsync(wizard, cancellationToken);
            acted = true;
        }

        if (wizard.Domain is not { } domain)
        {
            return;
        }

        if (!domain.IsActive && DomainState.Ownership(domain) != OwnershipState.Pending)
        {
            await SwitchOnAsync(wizard, domain, cancellationToken);
        }
        else if (!acted)
        {
            wizard.WriteDone(SetupChecklist.DomainItem(wizard.Current));
        }
    }

    /// <summary>
    /// Asks for a host until the server adds it: a text that is not a host is refused with a warning,
    /// a refusal of the server (for example <c>domain-taken</c>, with the DNS record that proves the ownership when the
    /// server names it) is shown and the host asked again.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the domain was added.</returns>
    private static async Task AddAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        while (true)
        {
            string answer = await wizard.Prompt.AskAsync(SetupQuestions.Domain, cancellationToken);
            string normalized;
            try
            {
                normalized = DomainInputs.ParseHost(answer);
            }
            catch (CliException ex) when (ex.ExitCode == ExitCodes.Usage)
            {
                wizard.Output.Warning(ex.Message);
                continue;
            }

            DomainAddition addition;
            try
            {
                addition = await DomainOperations.AddAsync(
                    wizard.Api,
                    wizard.DomainResolver,
                    answer,
                    makeDefault: true,
                    consentMode: null,
                    defaultOg: null,
                    cancellationToken);
            }
            catch (KyberwareApiException ex) when (TakenHost.Record(ex, normalized) is { } proof)
            {
                wizard.Output.WriteCopyable("DNS record", proof.Rows());
                wizard.WriteRejected(TakenHost.Refusal(
                    ex,
                    normalized,
                    proof,
                    "enter the host again, or run `kyberware setup` later",
                    recordShown: true));
                continue;
            }
            catch (KyberwareApiException ex) when (SetupWizard.IsRejection(ex))
            {
                wizard.WriteRejected(ex);
                continue;
            }

            wizard.SetDomain(addition.Domain);
            string host = addition.Domain.Host;
            wizard.Output.Success(
                "Domain " + host + " added." + (addition.MadeDefault ? " It is the default domain for new links." : string.Empty));
            WriteClearing(wizard, addition.Clearing);
            return;
        }
    }

    /// <summary>
    /// Asks which of several domains becomes the default until one is named and the server takes it:
    /// <c>PATCH {"is_default":true}</c>, then the other defaults are cleared.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when a domain is the default.</returns>
    private static async Task ChooseDefaultAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        wizard.Output.Warning("Several domains and none is the default for new links.");
        string question = SetupQuestions.DefaultDomain(wizard.Domains.Select(domain => domain.Host));
        while (true)
        {
            string answer = (await wizard.Prompt.AskAsync(question, cancellationToken)).Trim();
            DomainResponse? chosen = Find(wizard.Domains, answer);
            if (chosen is null)
            {
                wizard.Output.Warning(DomainResolver.NotADomain(answer).Message);
                continue;
            }

            DomainResponse updated;
            try
            {
                updated = await PatchAsync(wizard, chosen.Id, new UpdateDomainRequest { IsDefault = Change.To(true) }, cancellationToken);
            }
            catch (KyberwareApiException ex) when (SetupWizard.IsRejection(ex))
            {
                wizard.WriteRejected(ex);
                continue;
            }

            wizard.SetDomain(updated);
            DefaultClearing clearing = await DomainOperations.ClearOtherDefaultsAsync(
                wizard.Api,
                [.. wizard.Domains],
                updated.Id,
                cancellationToken);
            foreach (string cleared in clearing.Cleared)
            {
                if (wizard.Domains.Find(domain => string.Equals(domain.Host, cleared, StringComparison.Ordinal)) is { } other)
                {
                    wizard.UpdateDomain(other with { IsDefault = false });
                }
            }

            wizard.Output.Success(updated.Host + " is now the default domain.");
            WriteClearing(wizard, clearing);
            return;
        }
    }

    /// <summary>
    /// Offers to switch on a domain that is switched off (and not waiting for its DNS ownership record):
    /// <c>PATCH {"is_active":true}</c> on yes, a pointer to <c>kyberware domains edit</c> on no.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the question was answered.</returns>
    private static async Task SwitchOnAsync(SetupWizard wizard, DomainResponse domain, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (!await wizard.Prompt.ConfirmAsync(SetupQuestions.SwitchOn(domain.Host), true, cancellationToken))
            {
                wizard.Output.Info("Skipped. Switch it on later: `kyberware domains edit " + domain.Host + " --activate`");
                return;
            }

            DomainResponse updated;
            try
            {
                updated = await PatchAsync(wizard, domain.Id, new UpdateDomainRequest { IsActive = Change.To(true) }, cancellationToken);
            }
            catch (KyberwareApiException ex) when (SetupWizard.IsRejection(ex))
            {
                wizard.WriteRejected(ex);
                continue;
            }

            wizard.SetDomain(updated);
            wizard.Output.Success(updated.Host + " is switched on.");
            return;
        }
    }

    /// <summary>Changes a domain: <c>PATCH /api/v1/domains/{id}</c> with a new <c>Idempotency-Key</c>.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="id">The domain id.</param>
    /// <param name="request">The members to change.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The domain as the server answered.</returns>
    /// <exception cref="CliException">The key may not change domains (<see cref="AccessDenied.ChangeDomains"/>).</exception>
    private static async Task<DomainResponse> PatchAsync(
        SetupWizard wizard,
        Guid id,
        UpdateDomainRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await wizard.Api.SendAsync<UpdateDomainRequest, DomainResponse>(
                HttpMethod.Patch,
                DomainApi.Domain(id),
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeDomains(ex);
        }
    }

    /// <summary>The domain a typed host names, in any spelling <see cref="HostNormalizer"/> accepts.</summary>
    /// <param name="domains">The domains.</param>
    /// <param name="text">The typed host, trimmed.</param>
    /// <returns>The domain, or <see langword="null"/> when the text names none of them.</returns>
    private static DomainResponse? Find(List<DomainResponse> domains, string text) =>
        HostNormalizer.TryNormalize(text, out string host)
            ? domains.Find(domain => DomainResolver.SameHost(domain.Host, host))
            : null;

    /// <summary>
    /// Writes what happened to the other default domains: per cleared host
    /// <c>&lt;host&gt; is no longer the default domain.</c>, per refused one a warning.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="clearing">The outcome of the clearing.</param>
    private static void WriteClearing(SetupWizard wizard, DefaultClearing clearing)
    {
        foreach (string host in clearing.Cleared)
        {
            wizard.Output.Info(host + " is no longer the default domain.");
        }

        foreach ((string host, string message) in clearing.Failed)
        {
            wizard.Output.Warning(host + " is still marked as default too: " + message);
        }
    }
}
