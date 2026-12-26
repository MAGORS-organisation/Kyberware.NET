using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The background reads of a session: the webhooks (switched-off ones included), the newest 100 deliveries, the new
/// abuse reports (up to 200) and, for the panel, the domains. Each reads a list, waits out a rate limit and ends in a
/// <see cref="Readout{T}"/>, as the reads of <c>kyberware status</c> do.
/// </summary>
/// <remarks>
/// A 2xx is <see cref="ReadoutState.Read"/>; 403 and 404 are <see cref="ReadoutState.NotVisible"/>; any other API
/// failure, and every <see cref="CliException"/> the stream would recover from (<see cref="StreamErrors.Transient"/>:
/// no answer, an unreachable identity provider), is <see cref="ReadoutState.Failed"/> and read again at its next time.
/// A 401, every other <see cref="CliException"/> (a redirect, the token source's exit 4 or 5) and cancellation end the
/// session: they are thrown.
/// </remarks>
internal static class WatchReads
{
    /// <summary>
    /// Reads the webhooks, switched-off ones included: a delivery of a webhook that is not in the list makes the
    /// session read the webhooks again (<see cref="WatchSession"/>).
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The readout.</returns>
    public static Task<Readout<IReadOnlyList<WebhookResponse>>> WebhooksAsync(KyberwareApiClient api, CancellationToken cancellationToken) =>
        ReadAsync<WebhookResponse>(api, WebhookApi.Webhooks, (WebhookApi.IncludeDeleted, "true"), int.MaxValue, cancellationToken);

    /// <summary>Reads the newest deliveries of every webhook, newest first.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout; at most <see cref="WebhookApi.NewestDeliveries"/> deliveries.</returns>
    public static Task<Readout<IReadOnlyList<WebhookDeliveryResponse>>> DeliveriesAsync(
        KyberwareApiClient api,
        CancellationToken cancellationToken) =>
        ReadAsync<WebhookDeliveryResponse>(api, WebhookApi.Deliveries, null, WebhookApi.NewestDeliveries, cancellationToken);

    /// <summary>Reads the new abuse reports filed against the workspace's links.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout; at most <see cref="WorkspaceReader.AbuseReportLimit"/> reports, which means "or more".</returns>
    public static Task<Readout<IReadOnlyList<AbuseReportDetailResponse>>> NewAbuseReportsAsync(
        KyberwareApiClient api,
        CancellationToken cancellationToken) =>
        ReadAsync<AbuseReportDetailResponse>(
            api,
            OverviewApi.AbuseReports,
            ("status", WorkspaceReader.NewReportStatus),
            WorkspaceReader.AbuseReportLimit,
            cancellationToken);

    /// <summary>Reads the domains of the workspace.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The readout.</returns>
    public static Task<Readout<IReadOnlyList<DomainResponse>>> DomainsAsync(KyberwareApiClient api, CancellationToken cancellationToken) =>
        ReadAsync<DomainResponse>(api, DomainApi.Domains, null, int.MaxValue, cancellationToken);

    /// <summary>Reads one list and records how the read ended.</summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="api">The API client.</param>
    /// <param name="path">The path of the list.</param>
    /// <param name="filter">The name and the value of the one filter, or <see langword="null"/> for none.</param>
    /// <param name="most">The most items to read.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The readout.</returns>
    /// <exception cref="KyberwareApiException">The server answered 401.</exception>
    /// <exception cref="CliException">A failure the session does not recover from.</exception>
    private static async Task<Readout<IReadOnlyList<T>>> ReadAsync<T>(
        KyberwareApiClient api,
        string path,
        (string Name, string Value)? filter,
        int most,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);

        Dictionary<string, string?> query = new(StringComparer.Ordinal);
        if (filter is { } only)
        {
            query[only.Name] = only.Value;
        }

        try
        {
            ApiList<T> list = await api.GetListAsync<T>(path, query, cancellationToken, most, retryOnRateLimit: true);
            return new Readout<IReadOnlyList<T>>(ReadoutState.Read, list.Items, null);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return new Readout<IReadOnlyList<T>>(ReadoutState.NotVisible, null, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode != 401)
        {
            return new Readout<IReadOnlyList<T>>(ReadoutState.Failed, null, ex);
        }
        catch (CliException ex) when (StreamErrors.Transient(ex) is not null)
        {
            return new Readout<IReadOnlyList<T>>(ReadoutState.Failed, null, ex);
        }
    }
}
