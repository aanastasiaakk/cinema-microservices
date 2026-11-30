using Auth.Api.Services;
using Microsoft.AspNetCore.Authorization;

namespace Auth.Api.Authorization;

/// <summary>
/// Resource-based авторизація для /users/{id}: дозволено власнику (userId з токена == {id}) або ролі Admin.
/// Використання: await authorization.AuthorizeAsync(User, id, OwnerOrAdminRequirement.Policy).
/// </summary>
public sealed class OwnerOrAdminRequirement : IAuthorizationRequirement
{
    public const string Policy = "OwnerOrAdmin";
}

public sealed class OwnerOrAdminHandler : AuthorizationHandler<OwnerOrAdminRequirement, string>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnerOrAdminRequirement requirement, string userId)
    {
        if (context.User.IsInRole(Roles.Admin) || context.User.UserId() == userId)
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
