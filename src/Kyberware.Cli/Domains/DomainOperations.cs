using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Domains;

/// <summary>
/// The domain writes that <c>domains add</c>, <c>domains edit</c> and <c>setup</c> share: adding a
/// domain and keeping one default domain.
/// </summary>
/// <remarks>
/// The server does not keep the default exclusive, so the CLI does: the first domain of a workspace
/// becomes the default, and a new default clears every other one with its own
/// <c>PATCH {"is_default":false}</c> (new default first, then the others). Every write sends a new
/// <c>Idempotency-Key</c>.
/// </remarks>
internal static class DomainOperations
{
    /// <summary>Adds a domain (<c>POST /api/v1/domains</c>).</summary>
    /// <param name="api">The API client.</param>
    /// <param name="domains">The domains of the workspace; its list decides whether this is the first domain.</param>
    /// <param name="host">The host as typed; it is sent trimmed and the server normalizes it.</param>
    /// <param name="makeDefault">Whether the domain becomes the default domain for new links (<c>--default</c>).</param>
    /// <param name="consentMode">The consent mode override, or <see langword="null"/> to inherit the workspace's.</param>
    /// <param name="defaultOg">The default Open Graph values of the domain, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>
    /// The created domain. It is the default when <paramref name="makeDefault"/> is set or the workspace
    /// had no domain; then every other default domain of the list was cleared. When the key may not list
    /// domains, nothing decides the default but <paramref name="makeDefault"/>, and nothing is cleared.
    /// </returns>
    /// <exception cref="CliException">
    /// The key may not add domains (<see cref="AccessDenied.ChangeDomains"/>), or the server could not be
    /// reached; a clearing write that the server refused is reported in <see cref="DomainAddition.Clearing"/>.
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the domain, for example <c>domain-taken</c>.</exception>
    public static async Task<DomainAddition> AddAsync(
        KyberwareApiClient api,
        DomainResolver domains,
        string host,
        bool makeDefault,
        string? consentMode,
        OgMeta? defaultOg,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(host);

        IReadOnlyList<DomainResponse>? existing = await domains.TryListAsync(cancellationToken);
        bool isDefault = makeDefault || existing is { Count: 0 };
        CreateDomainRequest request = new()
        {
            Host = host.Trim(),
            IsDefault = isDefault,
            ConsentModeOverride = consentMode,
            DefaultOg = defaultOg,
        };

        DomainResponse created;
        try
        {
            created = await api.SendAsync<CreateDomainRequest, DomainResponse>(
                HttpMethod.Post,
                DomainApi.Domains,
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeDomains(ex);
        }

        DefaultClearing clearing = created.IsDefault && existing is not null
            ? await ClearOtherDefaultsAsync(api, existing, created.Id, cancellationToken)
            : DefaultClearing.None;
        return new DomainAddition(created, created.IsDefault, clearing);
    }

    /// <summary>
    /// Clears the default mark of every domain but one: <c>PATCH /api/v1/domains/{id}</c> with
    /// <c>{"is_default":false}</c> and a new <c>Idempotency-Key</c> for each domain marked default.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="domains">The domains of the workspace, as last read.</param>
    /// <param name="keep">The domain that stays the default.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>
    /// The hosts cleared and the hosts the server refused to change, each with the translated message
    /// (a refusal does not stop the other writes).
    /// </returns>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public static async Task<DefaultClearing> ClearOtherDefaultsAsync(
        KyberwareApiClient api,
        IReadOnlyList<DomainResponse> domains,
        Guid keep,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(domains);

        List<string> cleared = [];
        List<(string Host, string Message)> failed = [];
        foreach (DomainResponse domain in domains.Where(candidate => candidate.IsDefault && candidate.Id != keep))
        {
            try
            {
                _ = await api.SendAsync<UpdateDomainRequest, DomainResponse>(
                    HttpMethod.Patch,
                    DomainApi.Domain(domain.Id),
                    new UpdateDomainRequest { IsDefault = Change.To(false) },
                    IdempotencyKeys.New(),
                    cancellationToken);
                cleared.Add(domain.Host);
            }
            catch (KyberwareApiException ex)
            {
                failed.Add((domain.Host, ProblemTranslator.Translate(ex).Message));
            }
        }

        return new DefaultClearing(cleared, failed);
    }
}
