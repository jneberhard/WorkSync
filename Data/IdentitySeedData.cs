using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace WorkSync.Data;

public static class IdentitySeedData
{
    public static async Task SeedRolesAndUsersAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();

        var roleManager =
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        var userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var db =
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var configuration =
            scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var logger =
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
                .CreateLogger("IdentitySeedData");

        string[] roles = ["SuperUser", "Admin", "Leader", "Viewer"];

        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                EnsureSucceeded(
                    await roleManager.CreateAsync(new IdentityRole(role)),
                    $"create role {role}");
            }
        }

        if (await db.Tenants.AnyAsync(tenant => tenant.Id == 3735930))
        {
            await CreateUserIfMissing(
                userManager,
                "admin@worksync.com",
                configuration["SeedUsers:AdminPassword"],
                "Admin",
                tenantId: 3735930,
                logger: logger);

            await CreateUserIfMissing(
                userManager,
                "leader@worksync.com",
                configuration["SeedUsers:LeaderPassword"],
                "Leader",
                tenantId: 3735930,
                logger: logger);

            await CreateUserIfMissing(
                userManager,
                "viewer@worksync.com",
                configuration["SeedUsers:ViewerPassword"],
                "Viewer",
                tenantId: 3735930,
                logger: logger);
        }

        await CreateUserIfMissing(
            userManager,
            "superuser@worksync.com",
            configuration["SeedUsers:SuperUserPassword"],
            "SuperUser",
            tenantId: null,
            logger: logger);
    }

    private static async Task CreateUserIfMissing(
        UserManager<ApplicationUser> userManager,
        string email,
        string? initialPassword,
        string role,
        int? tenantId,
        ILogger logger)
    {
        var user = await userManager.FindByEmailAsync(email);

        if (user == null)
        {
            if (string.IsNullOrWhiteSpace(initialPassword))
            {
                logger.LogWarning(
                    "Seed user {Email} does not exist. Set its SeedUsers password configuration to create it.",
                    email);
                return;
            }

            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                IsApproved = true,
                TenantId = tenantId
            };

            var result = await userManager.CreateAsync(user, initialPassword);

            if (!result.Succeeded)
            {
                throw new Exception(
                    $"Failed to create user {email}: " +
                    string.Join(", ",
                        result.Errors.Select(e => e.Description)));
            }
        }
        else
        {
            var userNeedsUpdate = false;

            if (user.TenantId != tenantId)
            {
                user.TenantId = tenantId;
                userNeedsUpdate = true;
            }

            if (!user.EmailConfirmed)
            {
                user.EmailConfirmed = true;
                userNeedsUpdate = true;
            }

            if (!user.IsApproved)
            {
                user.IsApproved = true;
                userNeedsUpdate = true;
            }

            if (!string.Equals(user.UserName, email, StringComparison.OrdinalIgnoreCase))
            {
                user.UserName = email;
                userNeedsUpdate = true;
            }

            if (userNeedsUpdate)
            {
                EnsureSucceeded(
                    await userManager.UpdateAsync(user),
                    $"update user {email}");
            }

        }

        if (!await userManager.IsInRoleAsync(user, role))
        {
            EnsureSucceeded(
                await userManager.AddToRoleAsync(user, role),
                $"add {email} to role {role}");
        }
    }

    private static void EnsureSucceeded(IdentityResult result, string operation)
    {
        if (result.Succeeded)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Failed to {operation}: " +
            string.Join(", ", result.Errors.Select(error => error.Description)));
    }
}
