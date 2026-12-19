using Microsoft.AspNetCore.Authorization;

namespace Kyberware.Control.Identity;

/// <summary>
/// Requires a minimum role and, where the endpoint names one, a scope.
/// </summary>
/// <param name="MinimumRole">Weakest role that satisfies the policy.</param>
/// <remarks>
/// Expressed as a minimum rather than as a set of accepted role names so that the ordering in
/// <see cref="KyberwareRoles"/> is the single definition of who outranks whom. A credential whose role
/// this build does not recognise ranks below every requirement and therefore satisfies none.
/// </remarks>
public sealed record KyberwareRoleRequirement(string MinimumRole) : IAuthorizationRequirement;

/// <summary>
/// Requires that the caller's scope list permits an operation.
/// </summary>
/// <param name="Scope">The scope the endpoint needs, from <see cref="KyberwareScopes"/>.</param>
public sealed record KyberwareScopeRequirement(string Scope) : IAuthorizationRequirement;

/// <summary>
/// Evaluates <see cref="KyberwareRoleRequirement"/> against the caller.
/// </summary>
public sealed class KyberwareRoleAuthorizationHandler : AuthorizationHandler<KyberwareRoleRequirement>
{
    /// <inheritdoc />
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        KyberwareRoleRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);

        KyberwareCaller? caller = context.User.GetKyberwareCaller();

        // No caller, no tenant, or an unknown role: the requirement is simply not met. Nothing here
        // calls Fail(), because failing would also veto any other policy evaluated in the same
        // request; not succeeding is enough and is what leaves the outcome a deny.
        if (caller is not null
            && KyberwareRoles.Rank(caller.Role) >= KyberwareRoles.Rank(requirement.MinimumRole)
            && KyberwareRoles.IsKnown(caller.Role))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Evaluates <see cref="KyberwareScopeRequirement"/> against the caller.
/// </summary>
public sealed class KyberwareScopeAuthorizationHandler : AuthorizationHandler<KyberwareScopeRequirement>
{
    /// <inheritdoc />
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        KyberwareScopeRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);

        KyberwareCaller? caller = context.User.GetKyberwareCaller();

        if (caller is not null && caller.HasScope(requirement.Scope))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
