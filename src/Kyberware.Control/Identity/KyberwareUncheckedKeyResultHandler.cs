using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Kyberware.Control.Identity;

/// <summary>Says that nobody checked the key of the request.</summary>
/// <param name="Scheme">The authentication scheme of the key.</param>
/// <param name="IsBusy">This replica checks too many other keys (<see cref="KyberwareKeyCheckGate"/>). If not, the attempts of the
/// network are used up.</param>
internal sealed record KyberwareUncheckedKey(string Scheme, bool IsBusy = false);

/// <summary>Answers a request whose key nobody checked with <c>429</c>, and not with <c>401</c>.</summary>
/// <remarks>
/// <para>
/// The key can be correct. After a <c>401</c>, an SDK deletes its events, and a person makes a new key. After a <c>429</c>,
/// both try again later. The answer says nothing about the key: an unknown one gets it at the same moment too.
/// </para>
/// <para>
/// The authentication handlers cannot give this answer. With single sign-on, a policy has two schemes. Each of them sets the
/// status of a refused request, so the last one decides.
/// </para>
/// </remarks>
internal sealed class KyberwareUncheckedKeyResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _framework = new();

    /// <inheritdoc />
    public Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult) =>
        authorizeResult.Challenged
            && context.Features.Get<KyberwareUncheckedKey>() is { } key
            && policy.AuthenticationSchemes.Contains(key.Scheme)
            ? (key.IsBusy

                // Each try uses an attempt of the network. With this pause, a client does not use up its ten attempts in one minute.
                ? KyberwareProblem.RateLimited(10, "The server checks too many keys at this moment, so nobody checked this key. It can be correct.")

                // The attempts are there again after one minute.
                : KyberwareProblem.RateLimited(60, "This network needed too many checks of a key in the last minute, so nobody checked this key. It can be correct."))
                .ExecuteAsync(context)
            : _framework.HandleAsync(next, context, policy, authorizeResult);
}
