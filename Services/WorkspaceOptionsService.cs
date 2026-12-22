using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;

namespace WorkSync.Services;

public sealed class WorkspaceOptionsService(IDbContextFactory<ApplicationDbContext> factory, AuthenticationStateProvider authentication)
{
    public sealed record OwnerOption(string Value, string Label);
    public async Task<IReadOnlyList<OwnerOption>> GetOwnersAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var access = await TenantAccess.RequireAsync(db, (await authentication.GetAuthenticationStateAsync()).User, "Admin", "Leader");
        var users = await db.Users.AsNoTracking().Where(u => u.TenantId == access.TenantId && u.IsApproved && u.Email != null).ToListAsync();
        var members = await db.Members.AsNoTracking().Where(m => m.TenantId == access.TenantId && m.ActiveStatus).ToListAsync();
        return users.Select(u => new OwnerOption(u.Email!.Trim(), $"{u.FirstName} {u.LastName}".Trim() + $" ({u.Email})"))
            .Concat(members.Select(m => new OwnerOption(m.Email.Trim(), $"{m.FullName} ({m.Email})")))
            .Where(o => o.Value.Length is > 0 and <= 100)
            .GroupBy(o => o.Value, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }
    public async Task<IReadOnlyList<string>> GetDepartmentsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var access = await TenantAccess.RequireAsync(db, (await authentication.GetAuthenticationStateAsync()).User, "Admin", "Leader");
        var members = await db.Members.Where(m => m.TenantId == access.TenantId).Select(m => m.Department).Distinct().ToListAsync();
        var assignments = await db.Assignments.Where(a => a.TenantId == access.TenantId).Select(a => a.Department).Distinct().ToListAsync();
        var orders = await db.Workorders.Where(w => w.TenantId == access.TenantId).Select(w => w.Department).Distinct().ToListAsync();
        return members.Concat(assignments).Concat(orders).Select(d => d.Trim()).Where(d => d.Length is > 0 and <= 100)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
