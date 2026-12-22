using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;

namespace WorkSync.Services;

/// <summary>Checks the current account against the database, not merely the role in an old cookie.</summary>
public static class TenantAccess
{
    public sealed record Access(int TenantId, string UserId, string Role, string Email, string FullName);

    public static async Task<Access> RequireAsync(ApplicationDbContext db, ClaimsPrincipal principal, params string[] allowedRoles)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (principal.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(userId) ||
            !int.TryParse(principal.FindFirstValue("tenant_id"), out var tenantId))
            throw new UnauthorizedAccessException("An approved workspace account is required.");

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == userId && x.TenantId == tenantId && x.IsApproved);
        if (user is null || !await db.Tenants.AnyAsync(x => x.Id == tenantId && x.IsActive && x.IsApproved))
            throw new UnauthorizedAccessException("This workspace account is unavailable.");

        var roles = await (from link in db.UserRoles
                           join role in db.Roles on link.RoleId equals role.Id
                           where link.UserId == userId
                           select role.Name).ToListAsync();
        // Require a live role AND its matching authenticated claim. A stale elevation/demotion
        // must not take effect until authentication has been refreshed.
        var matchedRole = allowedRoles.FirstOrDefault(role => principal.IsInRole(role) && roles.Contains(role));
        if (matchedRole is null)
            throw new UnauthorizedAccessException("You do not have permission to perform this operation.");

        return new Access(tenantId, userId, matchedRole, user.Email ?? "", $"{user.FirstName} {user.LastName}".Trim());
    }
}
