using Kyberware.Domain.Analytics;

namespace Kyberware.Domain.Ports;

/// <summary>
/// Writes batches of SDK reported events (<c>POST /v1/events</c>).
/// </summary>
public interface ISdkEventWriter
{
    /// <summary>Writes one batch. An event with an identifier that is stored already is not stored again.</summary>
    /// <param name="batch">The events to write.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the batch is durable. The endpoint answers only after this.</returns>
    Task WriteBatchAsync(IReadOnlyList<SdkEvent> batch, CancellationToken ct);
}
