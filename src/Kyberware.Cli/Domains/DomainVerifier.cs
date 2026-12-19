using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Domains;

/// <summary>
/// Runs the two domain checks of <c>domains verify</c> and <c>setup</c>: the DNS ownership record,
/// once or every 30 seconds until a wait runs out, and the DNS, HTTPS and app association checks once.
/// </summary>
/// <remarks>
/// Both endpoints ignore the <c>Idempotency-Key</c>; every attempt still sends a new one, as every
/// write of the CLI does, and a retried check only adds a history row. A 403 becomes
/// <see cref="AccessDenied.ChangeDomains"/>. Ctrl+C during a wait ends it with an
/// <see cref="OperationCanceledException"/>, which the command turns into its own message.
/// </remarks>
internal static class DomainVerifier
{
    /// <summary>The time between two ownership checks of a wait.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    /// <summary>How long <c>domains verify --wait</c> and <c>setup</c> keep checking unless told otherwise.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Checks the DNS ownership record of a domain (<c>POST /api/v1/domains/{id}/verify-ownership</c>, no
    /// body). Call it only for a domain whose ownership is <see cref="OwnershipState.Pending"/>.
    /// </summary>
    /// <param name="context">The context of the invocation, for its output, verbose lines and waits.</param>
    /// <param name="api">The API client.</param>
    /// <param name="domains">Reads the domain again once the record was found.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="waitUpTo">
    /// How long to keep checking: 1 + floor(<paramref name="waitUpTo"/> / 30 s) checks with
    /// <see cref="CliContext.Delay"/> of <see cref="PollInterval"/> between them, announced by
    /// <c>Checking for the TXT record of &lt;host&gt; every 30 seconds for up to &lt;duration&gt;. Press
    /// Ctrl+C to stop.</c> and one verbose line per miss; <see langword="null"/> for one check.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests and the waits.</param>
    /// <returns>
    /// Whether the record was found, the domain (read again after a match), the last answer, the number
    /// of checks and whether a wait ran out.
    /// </returns>
    /// <exception cref="CliException">The key may not check domains, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused a check for another reason.</exception>
    /// <exception cref="OperationCanceledException">Ctrl+C during a check or a wait.</exception>
    public static async Task<OwnershipCheck> CheckOwnershipAsync(
        CliContext context,
        KyberwareApiClient api,
        DomainResolver domains,
        DomainResponse domain,
        TimeSpan? waitUpTo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(domain);

        int attempts = AttemptsFor(waitUpTo);
        if (waitUpTo is TimeSpan wait)
        {
            context.Output.Info(
                "Checking for the TXT record of " + domain.Host + " every 30 seconds for up to "
                    + DurationArgument.Format(wait) + ". Press Ctrl+C to stop.");
        }

        DomainVerificationResponse? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            if (attempt > 1)
            {
                await context.Delay(PollInterval, cancellationToken);
            }

            last = await PostAsync(api, DomainApi.VerifyOwnership(domain.Id), cancellationToken);
            if (last.Ok)
            {
                DomainResponse current = await domains.GetAsync(domain.Id, cancellationToken);
                return new OwnershipCheck(true, current, last, attempt, TimedOut: false);
            }

            if (waitUpTo is not null && context.Verbose)
            {
                context.WriteVerbose(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The TXT record of {domain.Host} is not visible yet (check {attempt} of {attempts})."));
            }
        }

        return new OwnershipCheck(false, domain, last, attempts, TimedOut: waitUpTo is not null);
    }

    /// <summary>
    /// Runs the DNS, HTTPS and app association checks of a domain once
    /// (<c>POST /api/v1/domains/{id}/verify</c>, no body); the server records them in the history.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The checks and the propagation notice.</returns>
    /// <exception cref="CliException">The key may not check domains, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused the check for another reason.</exception>
    public static Task<DomainVerificationResponse> CheckAssociationAsync(
        KyberwareApiClient api,
        DomainResponse domain,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(domain);

        return PostAsync(api, DomainApi.Verify(domain.Id), cancellationToken);
    }

    /// <summary>How many ownership checks a wait allows.</summary>
    /// <param name="waitUpTo">The wait, or <see langword="null"/> for none.</param>
    /// <returns>1 + floor(<paramref name="waitUpTo"/> / <see cref="PollInterval"/>); 1 without a wait.</returns>
    internal static int AttemptsFor(TimeSpan? waitUpTo)
    {
        if (waitUpTo is not TimeSpan wait || wait <= TimeSpan.Zero)
        {
            return 1;
        }

        long polls = wait.Ticks / PollInterval.Ticks;
        return (int)Math.Min(1 + polls, int.MaxValue);
    }

    /// <summary>Sends one check with a new <c>Idempotency-Key</c>.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="path">The path of the check.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer.</returns>
    private static async Task<DomainVerificationResponse> PostAsync(
        KyberwareApiClient api,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return await api.SendAsync<DomainVerificationResponse>(HttpMethod.Post, path, IdempotencyKeys.New(), cancellationToken, WriteReplay.NotProcessedOnly);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeDomains(ex);
        }
    }
}
