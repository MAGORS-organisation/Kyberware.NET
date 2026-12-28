using Kyberware.Control.Identity;

namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Who is making the request, in the terms the audit trail records.
/// </summary>
/// <param name="ActorType">Kind of actor: <c>user</c>, <c>api_key</c> or <c>system</c>.</param>
/// <param name="ActorId">
/// Identifier of the operator, or <see langword="null"/> for the system. A person whose token has no UUID has none either,
/// and the entry still says that a person acted.
/// </param>
/// <remarks>
/// The audit trail records an operator, an action, an object and a time, and deliberately has
/// nowhere to put an end user identifier. That is what keeps an append-only trail compatible with
/// the right to erasure: erasure only ever touches the click stream and the attributions.
/// </remarks>
internal readonly record struct RequestActor(string ActorType, Guid? ActorId)
{
    /// <summary>An action taken by the engine itself, for example by a worker.</summary>
    internal static RequestActor System { get; } = new("system", null);

    /// <summary>The operator who makes the request.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <returns>The actor.</returns>
    internal static RequestActor Of(KyberwareCaller caller) => new(caller.ActorType, caller.ActorId);
}
