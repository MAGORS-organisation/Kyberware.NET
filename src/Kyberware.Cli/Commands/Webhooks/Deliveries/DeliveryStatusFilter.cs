namespace Kyberware.Cli.Commands.Webhooks.Deliveries;

/// <summary>The states <c>webhooks deliveries list --status</c> filters on (<see cref="DeliveryStatusFilters"/>).</summary>
internal enum DeliveryStatusFilter
{
    /// <summary><c>failed</c>: given up, retrying, or the status <c>failed</c>.</summary>
    Failed,

    /// <summary><c>given-up</c> (or the wire value <c>dead</c>): the server gave the delivery up.</summary>
    GivenUp,

    /// <summary><c>retrying</c>: pending with an error, so it failed and will be retried.</summary>
    Retrying,

    /// <summary><c>waiting</c>: pending without an error.</summary>
    Waiting,

    /// <summary>The wire value <c>pending</c>: waiting or retrying.</summary>
    Pending,

    /// <summary><c>delivered</c>: the endpoint accepted it.</summary>
    Delivered,
}
