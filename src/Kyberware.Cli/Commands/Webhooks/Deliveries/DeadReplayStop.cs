namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>Why a run of <see cref="DeadDeliveryReplayer"/> stopped.</summary>
internal enum DeadReplayStop
{
    /// <summary>A batch sent nothing again: no given-up delivery of an active webhook is left.</summary>
    Drained,

    /// <summary>As many deliveries as the limit allows were sent again; more may remain.</summary>
    LimitReached,

    /// <summary>A batch sent a delivery again that this run had sent already: the worker gave it up again meanwhile.</summary>
    Repeated,

    /// <summary>A batch failed; the deliveries sent again before stay so.</summary>
    Failed,

    /// <summary>The user pressed Ctrl+C; the deliveries sent again before stay so.</summary>
    Cancelled,
}
