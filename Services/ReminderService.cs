using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;

namespace WorkSync.Services;

public sealed record ReminderItem(int Id, string Kind, string Title, string Owner, string Department,
    string Status, string? Priority, DateOnly? DueDate, bool IsMine);

public sealed record ReminderSnapshot(bool CanViewTeam, List<ReminderItem> Items);

/// <summary>Computes reminders on demand, from current workspace data. No emails or external messages are sent.</summary>
public sealed class ReminderService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AuthenticationStateProvider authenticationStateProvider)
{
    public async Task<ReminderSnapshot> GetRemindersAsync(CancellationToken cancellationToken = default)
    {
        var principal = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var access = await TenantAccess.RequireAsync(db, principal, "Admin", "Leader", "Viewer");
        var tenantId = access.TenantId;
        bool isAdmin = access.Role == "Admin";
        bool canViewTeam = access.Role is "Admin" or "Leader";

        // Legacy owner names are eligible only when unambiguous across both the account
        // roster and employee directory; canonical email ownership is preferred.
        var fullName = Normalize(access.FullName);
        var email = Normalize(access.Email);
        var userNames = await db.Users.AsNoTracking().Where(u => u.TenantId == tenantId)
            .Select(u => new { u.FirstName, u.LastName }).ToListAsync(cancellationToken);
        var directory = await db.Members.AsNoTracking().Where(m => m.TenantId == tenantId)
            .Select(m => new { m.FirstName, m.LastName, m.Email }).ToListAsync(cancellationToken);
        var unambiguousName = fullName.Length > 0 &&
            userNames.Count(u => Normalize($"{u.FirstName} {u.LastName}") == fullName) == 1 &&
            !directory.Any(m => Normalize($"{m.FirstName} {m.LastName}") == fullName &&
                Normalize(m.Email) != email) ? fullName : "";
        bool IsMine(string? owner)
        {
            var value = Normalize(owner);
            return value.Length > 0 && ((email.Length > 0 && value == email) ||
                (unambiguousName.Length > 0 && value == unambiguousName));
        }
        static DateOnly? ToDay(DateTime? date) => date is DateTime value ? DateOnly.FromDateTime(value) : null;
        // This query intentionally selects only the fields necessary for the reminder; it does
        // not return description, notes or other potentially sensitive project information.
        var assignments = await db.Assignments.AsNoTracking().Where(i => i.TenantId == tenantId && i.Status != "Completed")
            .Select(i => new { i.Id, i.Title, i.AssignedOwner, i.Department, i.Status, i.Priority, i.DueDate })
            .ToListAsync(cancellationToken);
        var workorders = await db.Workorders.AsNoTracking().Where(i => i.TenantId == tenantId && i.Status != "Completed")
            .Select(i => new { i.Id, i.Title, i.AssignedEmployee, i.Department, i.Status, i.DueDate })
            .ToListAsync(cancellationToken);
        var followUps = await db.FollowUpItems.AsNoTracking().Where(i => i.TenantId == tenantId &&
            i.Status != "Completed" && (isAdmin || !i.IsConfidential))
            .Select(i => new { i.Id, i.FollowUpItemTitle, i.AssignedOwner, i.Status, i.DueDate })
            .ToListAsync(cancellationToken);
        List<ReminderItem> items = [
            .. assignments.Select(i => new ReminderItem(i.Id, "Assignment", i.Title, i.AssignedOwner, i.Department,
                i.Status, i.Priority, ToDay(i.DueDate), IsMine(i.AssignedOwner))),
            .. workorders.Select(i => new ReminderItem(i.Id, "Workorder", i.Title, i.AssignedEmployee, i.Department,
                i.Status, null, ToDay(i.DueDate), IsMine(i.AssignedEmployee))),
            .. followUps.Select(i => new ReminderItem(i.Id, "Follow-up", i.FollowUpItemTitle, i.AssignedOwner, "",
                i.Status, null, ToDay(i.DueDate), IsMine(i.AssignedOwner)))
        ];
        return new ReminderSnapshot(canViewTeam, items.Where(i => canViewTeam || i.IsMine).ToList());
    }

    internal static string Normalize(string? text) => string.Join(' ',
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
