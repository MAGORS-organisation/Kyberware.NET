using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// Finds a link template by id or by name. A name is matched, trimmed and ignoring case, against the
/// template list, which the server limits to the 200 newest templates; an older template can only be
/// named by its id.
/// </summary>
internal sealed class TemplateResolver
{
    /// <summary>How many templates the server lists at most.</summary>
    public const int ListLimit = 200;

    /// <summary>The hint that names the list command.</summary>
    internal const string ListHint = "`kyberware links templates list` shows the templates.";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Whether every read waits out a rate limit (<c>retryOnRateLimit</c> of the client).</summary>
    private readonly bool _retryOnRateLimit;

    /// <summary>The template list once read.</summary>
    private IReadOnlyList<LinkTemplateResponse>? _templates;

    /// <summary>Creates the resolver.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="retryOnRateLimit">
    /// <see langword="true"/> to wait out a 429 on every read, as every read of a part 7 command does;
    /// <see langword="false"/>, the default, keeps the behaviour of the link commands.
    /// </param>
    public TemplateResolver(KyberwareApiClient api, bool retryOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _retryOnRateLimit = retryOnRateLimit;
    }

    /// <summary>The templates, newest first, at most <see cref="ListLimit"/>; read once.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The templates.</returns>
    public async Task<IReadOnlyList<LinkTemplateResponse>> ListAsync(CancellationToken cancellationToken)
    {
        if (_templates is null)
        {
            PagedResponse<LinkTemplateResponse> page = await _api.GetAsync<PagedResponse<LinkTemplateResponse>>(
                LinkApi.Templates,
                null,
                cancellationToken,
                _retryOnRateLimit);
            _templates = page.Items;
        }

        return _templates;
    }

    /// <summary>Finds a template by its id or its name.</summary>
    /// <param name="reference">A template id, or a name.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The template.</returns>
    /// <exception cref="CliException">
    /// No template has the id or name (exit code <see cref="ExitCodes.NotFound"/>), several have the
    /// name, or the reference is empty (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public async Task<LinkTemplateResponse> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        string text = reference.Trim();
        if (text.Length == 0)
        {
            throw new CliException("Name the template.", ExitCodes.Usage, ListHint);
        }

        if (Guid.TryParse(text, out Guid id))
        {
            try
            {
                return await _api.GetAsync<LinkTemplateResponse>(LinkApi.Template(id), null, cancellationToken, _retryOnRateLimit);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 404)
            {
                throw new CliException("There is no template with the id " + text + ".", ExitCodes.NotFound, ListHint, ex);
            }
        }

        IReadOnlyList<LinkTemplateResponse> templates = await ListAsync(cancellationToken);
        LinkTemplateResponse[] matches = templates
            .Where(template => string.Equals(template.Name.Trim(), text, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matches.Length == 1)
        {
            return matches[0];
        }

        if (matches.Length == 0)
        {
            string hint = templates.Count >= ListLimit
                ? "The server lists only the 200 newest templates, so an older one needs its id; " + ListHint
                : ListHint;
            throw new CliException("There is no template named \"" + text + "\".", ExitCodes.NotFound, hint);
        }

        throw new CliException(
            "Several templates are named \"" + text + "\": "
                + string.Join(", ", matches.Select(template => template.Id.ToString("D", CultureInfo.InvariantCulture))) + ".",
            ExitCodes.Usage,
            "Use the id.");
    }
}
