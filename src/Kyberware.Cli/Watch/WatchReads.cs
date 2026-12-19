using System.Globalization;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Watch;

/// <summary>
/// The background reads of a session: the webhooks (switched-off ones included), the newest 100 deliveries, the new
/// abuse reports (up to 200) and, for the panel, the domains. Each is a <c>GET</c> that waits out a rate limit and
/// ends in a <see cref="Readout{T}"/>, as the reads of <c>kyberware status</c> do.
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
    /// <summary>Reads the webhooks, switched-off ones included (a plain JSON array).</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout.</returns>
    public static Task<Readout<IReadOnlyList<WebhookResponse>>> WebhooksAsync(KyberwareApiClient api, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        return ReadAsync(() => api.GetAsync<IReadOnlyList<WebhookResponse>>(
            WebhookApi.Webhooks,
            null,
            cancellationToken,
            retryOnRateLimit: true));
    }

    /// <summary>Reads the newest deliveries of every webhook (a plain JSON array, newest first).</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout; at most <see cref="WebhookApi.MaxDeliveries"/> deliveries.</returns>
    public static Task<Readout<IReadOnlyList<WebhookDeliveryResponse>>> DeliveriesAsync(
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [WebhookApi.Limit] = WebhookApi.MaxDeliveries.ToString(CultureInfo.InvariantCulture),
        };
        return ReadAsync(() => api.GetAsync<IReadOnlyList<WebhookDeliveryResponse>>(
            WebhookApi.Deliveries,
            query,
            cancellationToken,
            retryOnRateLimit: true));
    }

    /// <summary>Reads the new abuse reports filed against the workspace's links.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout; at most <see cref="WorkspaceReader.AbuseReportLimit"/> reports, a full page meaning "or more".</returns>
    public static Task<Readout<IReadOnlyList<AbuseReportDetailResponse>>> NewAbuseReportsAsync(
        KyberwareApiClient api,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["status"] = WorkspaceReader.NewReportStatus,
            ["limit"] = WorkspaceReader.AbuseReportLimit.ToString(CultureInfo.InvariantCulture),
        };
        return ReadAsync(async () =>
        {
            PagedResponse<AbuseReportDetailResponse> page = await api.GetAsync<PagedResponse<AbuseReportDetailResponse>>(
                OverviewApi.AbuseReports,
                query,
                cancellationToken,
                retryOnRateLimit: true);
            return page.Items;
        });
    }

    /// <summary>Reads the domains of the workspace.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout.</returns>
    public static Task<Readout<IReadOnlyList<DomainResponse>>> DomainsAsync(KyberwareApiClient api, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        return ReadAsync(async () =>
        {
            PagedResponse<DomainResponse> page = await api.GetAsync<PagedResponse<DomainResponse>>(
                DomainApi.Domains,
                null,
                cancellationToken,
                retryOnRateLimit: true);
            return page.Items;
        });
    }

    /// <summary>Runs one read and records how it ended.</summary>
    /// <typeparam name="T">The data read.</typeparam>
    /// <param name="read">The read.</param>
    /// <returns>The readout.</returns>
    /// <exception cref="KyberwareApiException">The server answered 401.</exception>
    /// <exception cref="CliException">A failure the session does not recover from.</exception>
    private static async Task<Readout<T>> ReadAsync<T>(Func<Task<T>> read)
    {
        try
        {
            T value = await read();
            return new Readout<T>(ReadoutState.Read, value, null);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return new Readout<T>(ReadoutState.NotVisible, default, ex);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode != 401)
        {
            return new Readout<T>(ReadoutState.Failed, default, ex);
        }
        catch (CliException ex) when (StreamErrors.Transient(ex) is not null)
        {
            return new Readout<T>(ReadoutState.Failed, default, ex);
        }
    }
}
