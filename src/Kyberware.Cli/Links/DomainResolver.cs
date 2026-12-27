using System.Globalization;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Primitives;

namespace Kyberware.Cli.Links;

/// <summary>
/// Finds the link domains of the workspace by host or id. The domain list is read once per
/// invocation (<c>GET /api/v1/domains</c>, which needs the <c>domains:read</c> scope) and kept.
/// </summary>
/// <remarks>
/// <para>
/// Hosts are compared after <see cref="HostNormalizer.TryNormalize"/> on both sides, so case, a
/// trailing dot, an internationalized spelling, a leading <c>www.</c> or a whole URL do not matter.
/// </para>
/// <para>
/// A 403 becomes the failure of the forbidden factory the command passes in: the domain commands
/// name what they need (<c>AccessDenied.ReadDomains</c>, <c>AccessDenied.ChangeDomains</c>), the link
/// commands keep <see cref="MissingScope"/>. <see cref="TryListAsync"/> and <see cref="TryGetAsync"/>,
/// which feed warnings and choices only, answer <see langword="null"/> instead.
/// </para>
/// </remarks>
internal sealed class DomainResolver
{
    /// <summary>The hint of every unknown domain.</summary>
    internal const string ListHint = "`kyberware domains list` shows the domains.";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Turns a 403 into the failure the command shows.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>Whether every read waits out a rate limit (<c>retryOnRateLimit</c> of the client).</summary>
    private readonly bool _retryOnRateLimit;

    /// <summary>The domain list once read.</summary>
    private IReadOnlyList<DomainResponse>? _domains;

    /// <summary>The refusal of the domain list, once the server answered 403.</summary>
    private KyberwareApiException? _refusal;

    /// <summary>Creates the resolver.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="forbidden">
    /// Turns a 403 into the failure to show, for example <c>AccessDenied.ReadDomains</c>;
    /// <see langword="null"/> for <see cref="MissingScope"/>, the failure of the link commands.
    /// </param>
    /// <param name="retryOnRateLimit">
    /// <see langword="true"/> to wait out a 429 on every read, as every read of a part 7 command does;
    /// <see langword="false"/>, the default, keeps the behaviour of the commands of parts 5 and 6.
    /// </param>
    public DomainResolver(KyberwareApiClient api, Func<Exception?, CliException>? forbidden = null, bool retryOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _forbidden = forbidden ?? new Func<Exception?, CliException>(MissingScope);
        _retryOnRateLimit = retryOnRateLimit;
    }

    /// <summary>The domains of the workspace, read once.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domains, ordered by host as the server lists them.</returns>
    /// <exception cref="CliException">The key may not list domains (the forbidden factory's failure).</exception>
    public async Task<IReadOnlyList<DomainResponse>> ListAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DomainResponse>? domains = await TryListAsync(cancellationToken);
        return domains ?? throw _forbidden(_refusal);
    }

    /// <summary>
    /// The domains of the workspace, read once; a 403 is remembered and answered with
    /// <see langword="null"/>, also on every later call.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domains, or <see langword="null"/> when the key may not list them.</returns>
    /// <exception cref="KyberwareApiException">The server refused the list for another reason than 403.</exception>
    /// <exception cref="CliException">The server could not be reached.</exception>
    public async Task<IReadOnlyList<DomainResponse>?> TryListAsync(CancellationToken cancellationToken)
    {
        if (_domains is not null)
        {
            return _domains;
        }

        if (_refusal is not null)
        {
            return null;
        }

        try
        {
            _domains = (await _api.GetListAsync<DomainResponse>(
                DomainApi.Domains,
                null,
                cancellationToken,
                retryOnRateLimit: _retryOnRateLimit)).Items;
            return _domains;
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            _refusal = ex;
            return null;
        }
    }

    /// <summary>Reads one domain as it is now (<c>GET /api/v1/domains/{id}</c>), past the cached list.</summary>
    /// <param name="id">The domain id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain.</returns>
    /// <exception cref="CliException">
    /// There is no such domain (<c>There is no domain with the id &lt;id&gt;.</c>, exit code
    /// <see cref="ExitCodes.NotFound"/>), or the key may not read domains (the forbidden factory's failure).
    /// </exception>
    public async Task<DomainResponse> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetAsync<DomainResponse>(DomainApi.Domain(id), null, cancellationToken, _retryOnRateLimit);
        }
        catch (KyberwareApiException ex) when (ex.IsNotFound)
        {
            throw NoDomainWithId(id, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw _forbidden(ex);
        }
    }

    /// <summary>The failure for an id that no domain of the workspace has.</summary>
    /// <param name="id">The domain id.</param>
    /// <param name="cause">The refusal of the server.</param>
    /// <returns>The failure, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    public static CliException NoDomainWithId(Guid id, KyberwareApiException cause) => new(
        "There is no domain with the id " + id.ToString("D", CultureInfo.InvariantCulture) + ".",
        ExitCodes.NotFound,
        ListHint,
        cause);

    /// <summary>Finds a domain by its id or host.</summary>
    /// <param name="hostOrId">A domain id, or a host such as <c>go.example.com</c> in any spelling.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain.</returns>
    /// <exception cref="CliException">
    /// The text is empty (<c>Name the domain, for example go.example.com.</c>, exit code
    /// <see cref="ExitCodes.Usage"/>); the workspace has no such domain or the text is not a host
    /// (<see cref="NotADomain"/>, exit code <see cref="ExitCodes.NotFound"/>); or the key may not list
    /// domains (the forbidden factory's failure).
    /// </exception>
    public async Task<DomainResponse> ResolveAsync(string hostOrId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hostOrId);

        string text = hostOrId.Trim();
        if (text.Length == 0)
        {
            throw new CliException("Name the domain, for example go.example.com.", ExitCodes.Usage);
        }

        IReadOnlyList<DomainResponse> domains = await ListAsync(cancellationToken);
        DomainResponse? match = null;
        if (Guid.TryParse(text, out Guid id))
        {
            match = domains.FirstOrDefault(domain => domain.Id == id);
        }
        else if (HostNormalizer.TryNormalize(text, out string host))
        {
            match = domains.FirstOrDefault(domain => SameHost(domain.Host, host));
        }

        return match ?? throw NotADomain(text);
    }

    /// <summary>The id of a domain: a GUID is used as it is, without a request; a host is looked up.</summary>
    /// <param name="hostOrId">A domain id or a host.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain id.</returns>
    /// <exception cref="CliException">
    /// The text is empty, the host is not a domain of the workspace, or the key may not list domains.
    /// </exception>
    public async Task<Guid> ResolveIdAsync(string hostOrId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hostOrId);

        if (Guid.TryParse(hostOrId.Trim(), out Guid id))
        {
            return id;
        }

        DomainResponse domain = await ResolveAsync(hostOrId, cancellationToken);
        return domain.Id;
    }

    /// <summary>The domain with an id, for warnings only.</summary>
    /// <param name="id">The domain id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain, or <see langword="null"/> when it is unknown or the key may not list domains.</returns>
    public async Task<DomainResponse?> TryGetAsync(Guid id, CancellationToken cancellationToken)
    {
        IReadOnlyList<DomainResponse>? domains = await TryListAsync(cancellationToken);
        return domains?.FirstOrDefault(domain => domain.Id == id);
    }

    /// <summary>
    /// The domain new links go to (<see cref="DomainState.DefaultOf"/>): the default domain, else the only one.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain.</returns>
    /// <exception cref="CliException">
    /// The workspace has no domain (exit code <see cref="ExitCodes.NotFound"/>), several and none is the
    /// default (exit code <see cref="ExitCodes.Usage"/>), or the key may not list domains.
    /// </exception>
    public async Task<DomainResponse> DefaultAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DomainResponse> domains = await ListAsync(cancellationToken);
        if (domains.Count == 0)
        {
            throw new CliException(
                "This workspace has no domain yet, so a link cannot be created.",
                ExitCodes.NotFound,
                "Add one with `kyberware domains add <host>`.");
        }

        return DomainState.DefaultOf(domains) ?? throw new CliException(
            "This workspace has several domains and none is the default: "
                + string.Join(", ", domains.Select(domain => domain.Host)) + ".",
            ExitCodes.Usage,
            "Choose one with --domain <host>.");
    }

    /// <summary>
    /// The failure of the link commands for a key without the <c>domains:read</c> scope:
    /// <c>This API key lacks the domains:read scope, which the CLI needs to look up the link domain.</c>
    /// </summary>
    /// <param name="cause">The refusal, or <see langword="null"/>.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.Unauthorized"/>.</returns>
    internal static CliException MissingScope(Exception? cause) =>
        new(
            "This API key lacks the domains:read scope, which the CLI needs to look up the link domain.",
            ExitCodes.Unauthorized,
            "Name the domain by its id with --domain <id> (create, import), name the link by its slug or id, or use a key with domains:read.",
            cause);

    /// <summary>
    /// The failure for a host or id that is not a domain of the workspace:
    /// <c>&lt;text&gt; is not a domain of this workspace.</c> with <see cref="ListHint"/>. A key pasted by
    /// mistake is not repeated.
    /// </summary>
    /// <param name="hostOrId">The host or id as typed.</param>
    /// <returns>The exception, with exit code <see cref="ExitCodes.NotFound"/>.</returns>
    internal static CliException NotADomain(string hostOrId)
    {
        ArgumentNullException.ThrowIfNull(hostOrId);
        return new CliException(ApiKeyShape.RedactKeys(hostOrId) + " is not a domain of this workspace.", ExitCodes.NotFound, ListHint);
    }

    /// <summary>Whether two hosts name the same domain after normalization.</summary>
    /// <param name="left">A host.</param>
    /// <param name="right">A normalized host.</param>
    /// <returns><see langword="true"/> for the same host.</returns>
    internal static bool SameHost(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        string normalized = HostNormalizer.TryNormalize(left, out string host) ? host : left.Trim().ToLowerInvariant();
        return string.Equals(normalized, right, StringComparison.Ordinal);
    }
}
