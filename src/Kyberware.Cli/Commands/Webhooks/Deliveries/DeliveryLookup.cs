using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// Finds the delivery a <see cref="DeliveryReference"/> names among the newest 100 deliveries
/// (<c>GET /api/v1/webhooks/deliveries?limit=100</c>, read once). The server has no route for one delivery and
/// no cursor, so a whole id that is not among them is used as it is, and a short form matches only among them.
/// </summary>
internal sealed class DeliveryLookup
{
    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Builds the failure for a 403 of the list, the access-denied factory of the command.</summary>
    private readonly Func<Exception?, CliException> _forbidden;

    /// <summary>The deliveries once they were read; <see langword="null"/> before.</summary>
    private IReadOnlyList<WebhookDeliveryResponse>? _deliveries;

    /// <summary>Creates a lookup.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="forbidden">The access-denied factory of the command, for a 403 of the list.</param>
    public DeliveryLookup(KyberwareApiClient api, Func<Exception?, CliException> forbidden)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(forbidden);

        _api = api;
        _forbidden = forbidden;
    }

    /// <summary>
    /// The newest deliveries of every webhook, at most <see cref="WebhookApi.MaxDeliveries"/>, newest first. The
    /// first call reads them (a 429 is waited out); later calls return the same list.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The deliveries.</returns>
    /// <exception cref="CliException">The key may not read them (the forbidden factory), or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused the request otherwise.</exception>
    public async Task<IReadOnlyList<WebhookDeliveryResponse>> ListAsync(CancellationToken cancellationToken)
    {
        if (_deliveries is not null)
        {
            return _deliveries;
        }

        Dictionary<string, string?> query = new(StringComparer.Ordinal)
        {
            [WebhookApi.Limit] = WebhookApi.MaxDeliveries.ToString(CultureInfo.InvariantCulture),
        };
        IReadOnlyList<WebhookDeliveryResponse> listed;
        try
        {
            listed = await _api.GetAsync<IReadOnlyList<WebhookDeliveryResponse>>(
                WebhookApi.Deliveries,
                query,
                cancellationToken,
                retryOnRateLimit: true);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw _forbidden(ex);
        }

        _deliveries = listed;
        return listed;
    }

    /// <summary>Finds the delivery a reference names.</summary>
    /// <param name="reference">The reference, read with <see cref="DeliveryReference.Parse"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// The id of the delivery, and the delivery when it is among the newest ones; <see langword="null"/> for a
    /// whole id that is not (an older delivery, sent to the server as it is).
    /// </returns>
    /// <exception cref="CliException">
    /// A short form matches none (exit code <see cref="ExitCodes.NotFound"/>) or several (exit code
    /// <see cref="ExitCodes.Usage"/>), the key may not read the deliveries, or the server could not be reached.
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the list otherwise.</exception>
    public async Task<(Guid Id, WebhookDeliveryResponse? Listed)> ResolveAsync(
        DeliveryReference reference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        IReadOnlyList<WebhookDeliveryResponse> deliveries = await ListAsync(cancellationToken);
        if (reference.Id is Guid id)
        {
            return (id, deliveries.FirstOrDefault(delivery => delivery.Id == id));
        }

        IReadOnlyList<WebhookDeliveryResponse> matches = ShortId.Match(deliveries, delivery => delivery.Id, reference.Text);
        string shown = WebhookText.Echo(reference.Text);
        if (matches.Count == 1)
        {
            return (matches[0].Id, matches[0]);
        }

        if (matches.Count > 1)
        {
            throw new CliException(
                "Several deliveries have ids that end with " + shown + ": "
                    + string.Join(", ", matches.Select(delivery => delivery.Id.ToString("D", CultureInfo.InvariantCulture))) + ".",
                ExitCodes.Usage,
                "Name the delivery by its whole id.");
        }

        if (deliveries.Count == 0)
        {
            throw new CliException(
                "There are no webhook deliveries yet, so there is no delivery " + shown + ".",
                ExitCodes.NotFound,
                "`kyberware webhooks deliveries list` shows them once events were sent.");
        }

        throw new CliException(
            "None of the newest " + DisplayFormat.Count(deliveries.Count) + " deliveries has an id that ends with " + shown + ".",
            ExitCodes.NotFound,
            "Name it by its whole id: the CLI reads only the newest 100 deliveries.");
    }
}
