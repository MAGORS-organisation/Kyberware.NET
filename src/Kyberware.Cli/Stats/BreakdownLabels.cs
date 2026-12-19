using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The labels of the rows of a breakdown table: short links for a breakdown by link, template names for a
/// breakdown by template, display names for channels and platforms, else the keys. Only the table looks names
/// up; the machine formats carry the keys, so scripts get stable data and no extra requests.
/// </summary>
/// <remarks>
/// A breakdown by link reads at most <see cref="MaxLinkLookups"/> links (<c>GET /api/v1/links/{id}</c>), one per
/// shown row whose key is a link id; a link that is gone keeps its id. A breakdown by template reads the template
/// list once (<c>GET /api/v1/links/templates</c>, the newest 200). A refusal or a failure stops the lookups and
/// leaves a <see cref="Notice"/>; the breakdown itself is never lost to a label.
/// </remarks>
internal sealed class BreakdownLabels
{
    /// <summary>The most links a breakdown by link looks up.</summary>
    public const int MaxLinkLookups = 25;

    /// <summary>The dimension of the rows.</summary>
    private readonly StatsDimension _dimension;

    /// <summary>The names found, by key.</summary>
    private readonly Dictionary<string, string> _names;

    /// <summary>Creates the labels.</summary>
    /// <param name="dimension">The dimension of the rows.</param>
    /// <param name="names">The names found, by key.</param>
    /// <param name="notice">The sentence about names that could not be read, or <see langword="null"/>.</param>
    private BreakdownLabels(StatsDimension dimension, Dictionary<string, string> names, string? notice)
    {
        _dimension = dimension;
        _names = names;
        Notice = notice;
    }

    /// <summary>
    /// What the table says about names it could not read, for example <c>The rows show link ids, because this
    /// key may not read links.</c>; <see langword="null"/> when there is nothing to say.
    /// </summary>
    public string? Notice { get; }

    /// <summary>The labels that need no request: display names of channels and platforms, else the keys.</summary>
    /// <param name="dimension">The dimension of the rows.</param>
    /// <returns>The labels.</returns>
    public static BreakdownLabels Static(StatsDimension dimension)
    {
        ArgumentNullException.ThrowIfNull(dimension);
        return new BreakdownLabels(dimension, new Dictionary<string, string>(StringComparer.Ordinal), null);
    }

    /// <summary>
    /// Looks up the names of the shown rows of a breakdown by link or by template; any other dimension needs no
    /// request (<see cref="Static"/>).
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="dimension">The dimension of the rows.</param>
    /// <param name="shown">The rows the table shows, in order.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The labels; never fails for a refusal or a failed request, which leave a <see cref="Notice"/>.</returns>
    public static async Task<BreakdownLabels> ReadAsync(
        KyberwareApiClient api,
        StatsDimension dimension,
        IReadOnlyList<BreakdownRow> shown,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(dimension);
        ArgumentNullException.ThrowIfNull(shown);

        if (dimension.Equals(StatsDimension.Link))
        {
            return await ReadLinksAsync(api, dimension, shown, cancellationToken);
        }

        if (dimension.Equals(StatsDimension.Template))
        {
            return await ReadTemplatesAsync(api, dimension, cancellationToken);
        }

        return Static(dimension);
    }

    /// <summary>The label of a key: the name found for it, else <see cref="StatsDimension.StaticLabel"/>.</summary>
    /// <param name="key">The key as the server sent it.</param>
    /// <returns>The label, not yet made safe for a terminal.</returns>
    public string Of(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _names.TryGetValue(key, out string? name) ? name : _dimension.StaticLabel(key);
    }

    /// <summary>Looks up the short links of the shown rows, at most <see cref="MaxLinkLookups"/>.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="dimension">The link dimension.</param>
    /// <param name="shown">The rows the table shows.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The labels.</returns>
    private static async Task<BreakdownLabels> ReadLinksAsync(
        KyberwareApiClient api,
        StatsDimension dimension,
        IReadOnlyList<BreakdownRow> shown,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        int lookups = 0;
        foreach (BreakdownRow row in shown)
        {
            if (lookups >= MaxLinkLookups)
            {
                break;
            }

            // Merged rows have distinct keys, so no link is read twice.
            if (!IsLinkId(row.Key))
            {
                continue;
            }

            lookups++;
            try
            {
                LinkResponse link = await api.GetAsync<LinkResponse>(LinkApi.Link(row.Key), null, cancellationToken, retryOnRateLimit: true);
                names[row.Key] = LinkDisplay.ShortLink(link);
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 404)
            {
                // A deleted link keeps its id.
            }
            catch (KyberwareApiException ex) when (ex.StatusCode == 403)
            {
                return new BreakdownLabels(dimension, names, StatsNotices.LinkIdsForbidden);
            }
            catch (Exception ex) when (ex is KyberwareApiException or CliException)
            {
                return new BreakdownLabels(dimension, names, StatsNotices.LinkNamesFailed);
            }
        }

        return new BreakdownLabels(dimension, names, null);
    }

    /// <summary>Reads the template list once and names the templates by their ids.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="dimension">The template dimension.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The labels.</returns>
    private static async Task<BreakdownLabels> ReadTemplatesAsync(
        KyberwareApiClient api,
        StatsDimension dimension,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            IReadOnlyList<LinkTemplateResponse> templates =
                await new TemplateResolver(api, retryOnRateLimit: true).ListAsync(cancellationToken);
            foreach (LinkTemplateResponse template in templates)
            {
                names[template.Id.ToString("D", CultureInfo.InvariantCulture)] = template.Name;
            }
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            return new BreakdownLabels(dimension, names, StatsNotices.TemplateIdsForbidden);
        }
        catch (Exception ex) when (ex is KyberwareApiException or CliException)
        {
            return new BreakdownLabels(dimension, names, StatsNotices.TemplateNamesFailed);
        }

        return new BreakdownLabels(dimension, names, null);
    }

    /// <summary>Whether a key is a link id: ASCII digits only.</summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> for a link id.</returns>
    private static bool IsLinkId(string key) => key.Length > 0 && key.All(char.IsAsciiDigit);
}
