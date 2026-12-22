using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;
using WorkSync.Models;

namespace WorkSync.Services;

public sealed class ActivityHistoryService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AuthenticationStateProvider authenticationStateProvider)
{
    public async Task<List<ActivityEntry>> GetRecentAsync(string? kind = null, string? action = null)
    {
        var principal = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await TenantAccess.RequireAsync(db, principal, "Admin", "Leader");
        var query = db.Set<ActivityEntry>().AsNoTracking()
            .Where(e => e.TenantId == access.TenantId);
        if (access.Role != "Admin") query = query.Where(e => !e.AdminOnly);
        if (!string.IsNullOrEmpty(kind)) query = query.Where(e => e.ItemType == kind);
        if (!string.IsNullOrEmpty(action)) query = query.Where(e => e.Action == action);
        return await query.OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.Id)
            .Take(250).ToListAsync();
    }
}
