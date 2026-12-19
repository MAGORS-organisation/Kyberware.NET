namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>The result of a run of <see cref="DeadDeliveryReplayer"/>.</summary>
/// <param name="DeliveryIds">The ids of the deliveries the run sent again, without duplicates, in the order the batches named them.</param>
/// <param name="Stop">Why the run stopped.</param>
/// <param name="Failure">
/// For <see cref="DeadReplayStop.Failed"/> the failure (a <see cref="Http.KyberwareApiException"/> or a
/// <see cref="CliException"/>), for <see cref="DeadReplayStop.Cancelled"/> the
/// <see cref="OperationCanceledException"/>; <see langword="null"/> otherwise.
/// </param>
internal sealed record DeadReplayOutcome(IReadOnlyList<Guid> DeliveryIds, DeadReplayStop Stop, Exception? Failure);
