using Auth.Api.Authorization;
using Auth.Api.Contracts;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Auth.Api.Controllers;

/// <summary>
/// Ч.1 — керування користувачами і ролями (Таблиця 2). Admin-ендпоінти — [Authorize(Roles = "Admin")],
/// owner-ендпоінти — resource-based політика OwnerOrAdmin (userId з токена == {id} або Admin).
/// </summary>
[ApiController]
[Route("users")]
[Authorize]
[Produces("application/json")]
public sealed class UsersController(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles,
                                    RefreshTokenService refreshTokens, IAuthorizationService authorization,
                                    ILogger<UsersController> logger) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = Roles.Admin)]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        var list = await users.Users.AsNoTracking().OrderBy(u => u.UserName)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var result = new List<UserDto>();
        foreach (var u in list) result.Add(await ToDtoAsync(u));
        return result;
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<UserDto>> GetById(string id)
    {
        if (!await IsOwnerOrAdminAsync(id)) return Forbid();
        var user = await users.FindByIdAsync(id);
        return user is null ? NotFound() : await ToDtoAsync(user);
    }

    [HttpPut("{id}")]
    public async Task<ActionResult<UserDto>> Update(string id, UpdateUserRequest request)
    {
        if (!await IsOwnerOrAdminAsync(id)) return Forbid();
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        user.DisplayName = request.DisplayName;
        user.PhoneNumber = request.PhoneNumber;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return Problem(statusCode: 400, detail: string.Join(" ", result.Errors.Select(e => e.Description)));
        return await ToDtoAsync(user);
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = Roles.Admin)]
    public async Task<IActionResult> Delete(string id)
    {
        if (id == User.UserId()) return Problem(statusCode: 400, title: "Admin cannot delete own account");
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        await users.DeleteAsync(user);                                   // refresh-токени видаляються каскадно
        logger.LogInformation("User {UserId} deleted by {AdminId}", id, User.UserId());
        return NoContent();
    }

    [HttpGet("{id}/refresh-tokens")]
    public async Task<ActionResult<IReadOnlyList<RefreshTokenDto>>> RefreshTokens(string id, CancellationToken ct)
    {
        if (!await IsOwnerOrAdminAsync(id)) return Forbid();
        var history = await refreshTokens.HistoryAsync(id, ct);
        return history.Select(t => new RefreshTokenDto(t.Id, t.CreatedAt, t.ExpiresAt, t.CreatedByIp, t.RevokedAt, t.ReasonRevoked, t.IsActive)).ToList();
    }

    [HttpGet("{id}/roles")]
    public async Task<ActionResult<IReadOnlyList<string>>> GetRoles(string id)
    {
        var user = await users.FindByIdAsync(id);
        return user is null ? NotFound() : (await users.GetRolesAsync(user)).ToList();
    }

    [HttpPost("{id}/roles")]
    [Authorize(Roles = Roles.Admin)]
    public async Task<IActionResult> AssignRole(string id, AssignRoleRequest request)
    {
        if (!await roles.RoleExistsAsync(request.Role)) return Problem(statusCode: 400, title: $"Unknown role '{request.Role}'");
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (await users.IsInRoleAsync(user, request.Role)) return NoContent();
        await users.AddToRoleAsync(user, request.Role);
        logger.LogInformation("Role {Role} assigned to {UserId} by {AdminId}", request.Role, id, User.UserId());
        return NoContent();
    }

    [HttpDelete("{id}/roles/{role}")]
    [Authorize(Roles = Roles.Admin)]
    public async Task<IActionResult> RemoveRole(string id, string role)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (!await users.IsInRoleAsync(user, role)) return NotFound();
        await users.RemoveFromRoleAsync(user, role);
        logger.LogInformation("Role {Role} removed from {UserId} by {AdminId}", role, id, User.UserId());
        return NoContent();
    }

    private async Task<bool> IsOwnerOrAdminAsync(string id) =>
        (await authorization.AuthorizeAsync(User, id, OwnerOrAdminRequirement.Policy)).Succeeded;

    private async Task<UserDto> ToDtoAsync(ApplicationUser u) => new(
        u.Id, u.UserName!, u.Email!, u.EmailConfirmed, u.DisplayName, u.PhoneNumber, u.CreatedAt,
        u.LockoutEnd > DateTimeOffset.UtcNow, (await users.GetRolesAsync(u)).ToList());
}
