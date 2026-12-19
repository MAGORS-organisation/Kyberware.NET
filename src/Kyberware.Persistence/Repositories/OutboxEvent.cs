namespace Kyberware.Persistence.Repositories;

/// <summary>
/// A webhook event that is written to the outbox in the same transaction as the change it
/// announces.
/// </summary>
/// <param name="EventType">Event type, for example <c>link.created</c>.</param>
/// <param name="PayloadJson">
/// The envelope, already rendered, because the signature covers exactly the bytes that will be sent.
/// </param>
public sealed record OutboxEvent(string EventType, string PayloadJson);
