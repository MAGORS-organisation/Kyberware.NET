using System.Globalization;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Apps;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// Reads what <c>kyberware status</c> and <c>kyberware setup</c> show about the workspace: the
/// workspace itself, its domains, apps, links and SDK keys, and for the health checks its API keys,
/// webhooks, webhook deliveries and new abuse reports (part 6 spec §1.21). It only reads: no write and
/// no <c>Idempotency-Key</c>.
/// </summary>
/// <remarks>
/// <para>
/// The requests are made one after another in a fixed order, so the output does not depend on timing:
/// <c>GET /api/v1/tenants/me</c>, <c>/api/v1/domains</c>, <c>/api/v1/apps</c>,
/// <c>/api/v1/links?includeArchived=true&amp;limit=2</c>, <c>/api/v1/apps/{id}/sdk-keys</c> per app (at
/// most <see cref="SdkKeyAppLimit"/>, stopping at the first active key), then with the health checks
/// <c>/api/v1/api-keys</c>, <c>/api/v1/webhooks?onlyActive=true</c>,
/// <c>/api/v1/webhooks/deliveries?limit=100</c> (only when an active webhook is listed) and
/// <c>/api/v1/abuse-reports?status=new&amp;limit=200</c>: at most 18 requests.
/// </para>
/// <para>
/// A 403 or 404 makes a read <see cref="ReadoutState.NotVisible"/> and any other error answer, a 429
/// included, <see cref="ReadoutState.Failed"/>, without stopping. Only the workspace read stops on an
/// error other than 403 or 404 (the <see cref="KyberwareApiException"/> propagates, so the command shows
/// the translated message and exit code). A 401 anywhere, a request without an answer
/// (<see cref="CliException"/>) and cancellation always propagate.
/// </para>
/// </remarks>
internal sealed class WorkspaceReader
{
    /// <summary>How many links are read: two tell "none", "one" and "more" apart.</summary>
    public const int LinkSampleSize = 2;

    /// <summary>How many apps, in list order, have their SDK keys read at most.</summary>
    public const int SdkKeyAppLimit = 10;

    /// <summary>How many of the newest webhook deliveries are asked for (the server's default cap).</summary>
    public const int DeliveryLimit = 100;

    /// <summary>How many new abuse reports are asked for (the server's default cap); a full page means "or more".</summary>
    public const int AbuseReportLimit = 200;

    /// <summary>The abuse report status that counts as new.</summary>
    public const string NewReportStatus = "new";

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Creates the reader.</summary>
    /// <param name="api">The API client, signed in with the profile's key.</param>
    public WorkspaceReader(KyberwareApiClient api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <summary>Reads the workspace.</summary>
    /// <param name="includeHealth">
    /// <see langword="true"/> to read the API keys, webhooks, deliveries and abuse reports as well
    /// (<c>status</c>); <see langword="false"/> for the setup steps alone (<c>setup</c>), whose snapshot
    /// leaves those readouts <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="KyberwareApiException">
    /// The server answered 401 to any request, or the workspace read with another error than 403 or 404.
    /// </exception>
    /// <exception cref="CliException">A request got no answer, or its answer could not be read.</exception>
    public async Task<WorkspaceSnapshot> ReadAsync(bool includeHealth, CancellationToken cancellationToken)
    {
        Readout<TenantResponse> tenant = await ReadTenantAsync(cancellationToken);
        Readout<IReadOnlyList<DomainResponse>> domains =
            await TryReadAsync(() => ReadPageAsync<DomainResponse>(DomainApi.Domains, cancellationToken));
        Readout<IReadOnlyList<AppResponse>> apps =
            await TryReadAsync(() => ReadPageAsync<AppResponse>(AppApi.Apps, cancellationToken));
        Readout<IReadOnlyList<LinkResponse>> links = await TryReadAsync(() => ReadLinksAsync(cancellationToken));
        Readout<SdkKeyFinding> sdkKey = await FindSdkKeyAsync(apps, cancellationToken);

        if (!includeHealth)
        {
            return new WorkspaceSnapshot(tenant, domains, apps, links, sdkKey, null, null, null, null);
        }

        Readout<IReadOnlyList<ApiKeyResponse>> apiKeys =
            await TryReadAsync(() => ReadPageAsync<ApiKeyResponse>(ApiKeyApi.ApiKeys, cancellationToken));
        Readout<IReadOnlyList<WebhookResponse>> webhooks = await TryReadAsync(() => ReadWebhooksAsync(cancellationToken));
        Readout<IReadOnlyList<WebhookDeliveryResponse>>? deliveries =
            webhooks is { State: ReadoutState.Read, Value: { } listed } && listed.Any(webhook => webhook.IsActive)
                ? await TryReadAsync(() => ReadDeliveriesAsync(cancellationToken))
                : null;
        Readout<IReadOnlyList<AbuseReportDetailResponse>> abuseReports =
            await TryReadAsync(() => ReadAbuseReportsAsync(cancellationToken));

        return new WorkspaceSnapshot(tenant, domains, apps, links, sdkKey, apiKeys, webhooks, deliveries, abuseReports);
    }

    /// <summary>
    /// Runs one read and records how it ended: 403 and 404 as <see cref="ReadoutState.NotVisible"/>,
    /// every other error answer but 401 as <see cref="ReadoutState.Failed"/>.
    /// </summary>
    /// <typeparam name="T">The data read.</typeparam>
    /// <param name="read">The read.</param>
    /// <returns>The readout.</returns>
    private static async Task<Readout<T>> TryReadAsync<T>(Func<Task<T>> read)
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
    }

    /// <summary>Reads the workspace; a 403 or 404 makes it not visible, any other error stops.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The readout, never <see cref="ReadoutState.Failed"/>.</returns>
    private async Task<Readout<TenantResponse>> ReadTenantAsync(CancellationToken cancellationToken)
    {
        try
        {
            TenantResponse tenant = await _api.GetAsync<TenantResponse>(AuthCommands.TenantPath, null, cancellationToken);
            return new Readout<TenantResponse>(ReadoutState.Read, tenant, null);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return new Readout<TenantResponse>(ReadoutState.NotVisible, null, ex);
        }
    }

    /// <summary>Reads a page document without query parameters and returns its items.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The items.</returns>
    private async Task<IReadOnlyList<T>> ReadPageAsync<T>(string path, CancellationToken cancellationToken)
    {
        PagedResponse<T> page = await _api.GetAsync<PagedResponse<T>>(path, null, cancellationToken);
        return page.Items;
    }

    /// <summary>Reads the two newest links, archived ones included.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>At most <see cref="LinkSampleSize"/> links, newest first.</returns>
    private async Task<IReadOnlyList<LinkResponse>> ReadLinksAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["includeArchived"] = "true",
            ["limit"] = LinkSampleSize.ToString(CultureInfo.InvariantCulture),
        };
        PagedResponse<LinkResponse> page = await _api.GetAsync<PagedResponse<LinkResponse>>(LinkApi.Links, query, cancellationToken);
        return page.Items;
    }

    /// <summary>
    /// Looks for an active SDK key: the key lists of the first <see cref="SdkKeyAppLimit"/> apps in list
    /// order, one after another, until one holds an active key. The first refused or failed list ends the
    /// search with its state.
    /// </summary>
    /// <param name="apps">The apps readout; when it is not read, the search carries its state and error.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The readout of the search.</returns>
    private async Task<Readout<SdkKeyFinding>> FindSdkKeyAsync(
        Readout<IReadOnlyList<AppResponse>> apps,
        CancellationToken cancellationToken)
    {
        if (apps is not { State: ReadoutState.Read, Value: { } list })
        {
            return new Readout<SdkKeyFinding>(apps.State, null, apps.Error);
        }

        foreach (AppResponse app in list.Take(SdkKeyAppLimit))
        {
            Readout<IReadOnlyList<SdkKeyResponse>> keys =
                await TryReadAsync(() => ReadPageAsync<SdkKeyResponse>(AppApi.SdkKeys(app.Id), cancellationToken));
            if (keys is not { State: ReadoutState.Read, Value: { } found })
            {
                return new Readout<SdkKeyFinding>(keys.State, null, keys.Error);
            }

            SdkKeyResponse? active = found.FirstOrDefault(key => key.IsActive);
            if (active is not null)
            {
                return new Readout<SdkKeyFinding>(ReadoutState.Read, new SdkKeyFinding(active, app), null);
            }
        }

        return new Readout<SdkKeyFinding>(ReadoutState.Read, null, null);
    }

    /// <summary>Reads the active webhook subscriptions (a plain JSON array).</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The subscriptions.</returns>
    private Task<IReadOnlyList<WebhookResponse>> ReadWebhooksAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["onlyActive"] = "true",
        };
        return _api.GetAsync<IReadOnlyList<WebhookResponse>>(OverviewApi.Webhooks, query, cancellationToken);
    }

    /// <summary>Reads the newest webhook deliveries of every subscription (a plain JSON array).</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>At most <see cref="DeliveryLimit"/> deliveries, newest first.</returns>
    private Task<IReadOnlyList<WebhookDeliveryResponse>> ReadDeliveriesAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["limit"] = DeliveryLimit.ToString(CultureInfo.InvariantCulture),
        };
        return _api.GetAsync<IReadOnlyList<WebhookDeliveryResponse>>(OverviewApi.Deliveries, query, cancellationToken);
    }

    /// <summary>Reads the new abuse reports.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>At most <see cref="AbuseReportLimit"/> reports.</returns>
    private async Task<IReadOnlyList<AbuseReportDetailResponse>> ReadAbuseReportsAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            ["status"] = NewReportStatus,
            ["limit"] = AbuseReportLimit.ToString(CultureInfo.InvariantCulture),
        };
        PagedResponse<AbuseReportDetailResponse> page =
            await _api.GetAsync<PagedResponse<AbuseReportDetailResponse>>(OverviewApi.AbuseReports, query, cancellationToken);
        return page.Items;
    }
}
