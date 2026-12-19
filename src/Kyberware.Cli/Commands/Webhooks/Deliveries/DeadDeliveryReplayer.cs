using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Webhooks;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>
/// Sends the given-up deliveries of the active webhooks again in batches
/// (<c>POST /api/v1/webhooks/deliveries/replay-dead?limit=&lt;n&gt;[&amp;subscriptionId=&lt;id&gt;]</c>), until a batch
/// sends nothing, the limit is reached, a batch repeats a delivery of this run, or a batch fails.
/// </summary>
/// <remarks>
/// <para>
/// The server clamps every batch to <c>min(MaxDeliveryPageSize, 500)</c>, which may be configured below 100, so a
/// batch shorter than asked does not mean that nothing is left: only an empty batch ends the run as
/// <see cref="DeadReplayStop.Drained"/>, which costs one empty request per run.
/// </para>
/// <para>
/// Every batch is a logical request of its own with a fresh idempotency key; it keeps the full retry policy,
/// because a repeated batch only queues the next given-up deliveries.
/// </para>
/// </remarks>
internal sealed class DeadDeliveryReplayer
{
    /// <summary>The most deliveries one batch asks for.</summary>
    public const int BatchSize = WebhookApi.MaxDeliveries;

    /// <summary>The API client.</summary>
    private readonly KyberwareApiClient _api;

    /// <summary>Receives one <c>--verbose</c> line per batch that sent deliveries again, or <see langword="null"/>.</summary>
    private readonly Action<string>? _verboseLog;

    /// <summary>Creates a replayer.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="verboseLog">Receives one line per batch that sent deliveries again, or <see langword="null"/>.</param>
    public DeadDeliveryReplayer(KyberwareApiClient api, Action<string>? verboseLog)
    {
        ArgumentNullException.ThrowIfNull(api);

        _api = api;
        _verboseLog = verboseLog;
    }

    /// <summary>Runs the batches.</summary>
    /// <param name="webhookId">The webhook whose given-up deliveries are sent again, or <see langword="null"/> for every active webhook.</param>
    /// <param name="limit">The most deliveries the run sends again, at least 1.</param>
    /// <param name="cancellationToken">Cancels the run between and during the batches.</param>
    /// <returns>
    /// The deliveries sent again and why the run stopped. A failed batch and Ctrl+C are returned in
    /// <see cref="DeadReplayOutcome.Failure"/>, never thrown, so the caller can report what was sent before.
    /// </returns>
    public async Task<DeadReplayOutcome> RunAsync(Guid? webhookId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        List<Guid> ids = [];
        HashSet<Guid> seen = [];
        int batch = 0;
        while (true)
        {
            int size = Math.Min(BatchSize, limit - ids.Count);
            WebhookDeliveryReplayResponse response;
            try
            {
                response = await _api.SendAsync<WebhookDeliveryReplayResponse>(
                    HttpMethod.Post,
                    PathOf(size, webhookId),
                    IdempotencyKeys.New(),
                    cancellationToken,
                    WriteReplay.NotProcessedOnly);
            }
            catch (Exception ex) when (ex is KyberwareApiException or CliException)
            {
                return new DeadReplayOutcome(ids, DeadReplayStop.Failed, ex);
            }
            catch (OperationCanceledException ex)
            {
                return new DeadReplayOutcome(ids, DeadReplayStop.Cancelled, ex);
            }

            IReadOnlyList<Guid> returned = response.DeliveryIds ?? [];
            if (returned.Count == 0)
            {
                return new DeadReplayOutcome(ids, DeadReplayStop.Drained, null);
            }

            batch++;
            bool repeated = false;
            foreach (Guid id in returned)
            {
                if (seen.Add(id))
                {
                    ids.Add(id);
                }
                else
                {
                    repeated = true;
                }
            }

            _verboseLog?.Invoke(
                "Queued " + (returned.Count == 1 ? "1 given-up delivery" : DisplayFormat.Count(returned.Count) + " given-up deliveries")
                    + " again (batch " + batch.ToString(CultureInfo.InvariantCulture) + ").");

            if (repeated)
            {
                return new DeadReplayOutcome(ids, DeadReplayStop.Repeated, null);
            }

            if (ids.Count >= limit)
            {
                return new DeadReplayOutcome(ids, DeadReplayStop.LimitReached, null);
            }
        }
    }

    /// <summary>
    /// The path of one batch with its query: the <c>SendAsync</c> overloads take no query, and both values are
    /// digits and hex, so nothing needs escaping.
    /// </summary>
    /// <param name="size">The most deliveries the batch asks for.</param>
    /// <param name="webhookId">The webhook, or <see langword="null"/> for every active webhook.</param>
    /// <returns>The path, for example <c>/api/v1/webhooks/deliveries/replay-dead?limit=100</c>.</returns>
    internal static string PathOf(int size, Guid? webhookId)
    {
        string path = WebhookApi.ReplayDead + "?" + WebhookApi.Limit + "=" + size.ToString(CultureInfo.InvariantCulture);
        return webhookId is Guid id
            ? path + "&" + WebhookApi.SubscriptionId + "=" + id.ToString("D", CultureInfo.InvariantCulture)
            : path;
    }
}
