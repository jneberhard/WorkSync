using System.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;
using WorkSync.Models;

namespace WorkSync.Services;

public enum PersonalWorkKind { Assignment, Workorder, FollowUp }

public sealed record PersonalWorkCard(PersonalWorkKind Kind, int Id, string Title, string Owner,
    string Department, DateTime? DueDate, string Priority, string Status);

/// <summary>Personal progress updates and the team assignment board. Every call verifies the
/// live user, tenant and permissions; callers cannot change ownership or other task fields.</summary>
public sealed class PersonalWorkService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AuthenticationStateProvider authenticationStateProvider)
{
    public static readonly IReadOnlyList<string> Statuses = Array.AsReadOnly(new[] { "Open", "In Progress", "Completed" });
    private sealed record Access(int TenantId, string Email, string FullName, bool Admin, bool UniqueName);
    private static string Name(string? value) => string.Join(" ",
        (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    private static string FullName(ApplicationUser user) => Name($"{user.FirstName} {user.LastName}");

    private async Task<Access> GetAccessAsync(ApplicationDbContext db, bool teamBoard)
    {
        var principal = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        var access = await TenantAccess.RequireAsync(db, principal,
            teamBoard ? ["Admin", "Leader"] : ["Admin", "Leader", "Viewer"]);
        var tenantId = access.TenantId;
        var fullName = Name(access.FullName);
        var email = Name(access.Email);
        var uniqueName = false;
        if (!teamBoard && fullName.Length != 0)
        {
            var tenantUsers = await db.Users.AsNoTracking()
                .Where(u => u.TenantId == tenantId)
                .ToListAsync();
            var directory = await db.Members.AsNoTracking()
                .Where(m => m.TenantId == tenantId).ToListAsync();
            // Legacy name-only assignments must not be exposed where a same-name account
            // or a directory record with a different email makes the owner ambiguous.
            uniqueName = tenantUsers.Count(u => FullName(u) == fullName) == 1
                && !directory.Any(m => Name(m.FullName) == fullName && Name(m.Email) != email);
        }
        return new Access(tenantId, email, fullName, access.Role == "Admin", uniqueName);
    }

    private static bool IsOwner(Access access, string owner)
    {
        var candidate = Name(owner);
        var email = access.Email;
        return candidate.Length > 0 && ((email.Length > 0 && candidate == email)
            || (access.UniqueName && candidate == access.FullName));
    }

    public async Task<IReadOnlyList<PersonalWorkCard>> GetCardsAsync(bool teamBoard = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await GetAccessAsync(db, teamBoard);
        var assignments = await db.Assignments.AsNoTracking().Where(x => x.TenantId == access.TenantId).ToListAsync();
        var cards = assignments.Where(x => teamBoard || IsOwner(access, x.AssignedOwner))
            .Select(x => new PersonalWorkCard(PersonalWorkKind.Assignment, x.Id, x.Title, x.AssignedOwner,
                x.Department, x.DueDate, x.Priority, x.Status)).ToList();
        if (!teamBoard)
        {
            var orders = await db.Workorders.AsNoTracking().Where(x => x.TenantId == access.TenantId).ToListAsync();
            cards.AddRange(orders.Where(x => IsOwner(access, x.AssignedEmployee))
                .Select(x => new PersonalWorkCard(PersonalWorkKind.Workorder, x.Id, x.Title, x.AssignedEmployee,
                    x.Department, x.DueDate, "", x.Status)));
            var followUps = await db.FollowUpItems.AsNoTracking()
                .Where(x => x.TenantId == access.TenantId && (access.Admin || !x.IsConfidential)).ToListAsync();
            cards.AddRange(followUps.Where(x => IsOwner(access, x.AssignedOwner))
                .Select(x => new PersonalWorkCard(PersonalWorkKind.FollowUp, x.Id, x.FollowUpItemTitle, x.AssignedOwner,
                    "", x.DueDate, "", x.Status)));
        }
        return cards.OrderBy(x => x.DueDate is null).ThenBy(x => x.DueDate).ThenBy(x => x.Title).ToList();
    }

    public async Task<bool> SetStatusAsync(PersonalWorkKind kind, int id, string status,
        string expectedStatus, bool teamBoard = false)
    {
        if (!Statuses.Contains(status) || teamBoard && kind != PersonalWorkKind.Assignment)
            throw new ArgumentException("Invalid task or status.");
        // Serializable transaction ensures an owner or role change racing the update cannot
        // silently turn an authorized write into a write to another person's task.
        await using var strategyContext = await dbFactory.CreateDbContextAsync();
        var strategy = strategyContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var access = await GetAccessAsync(db, teamBoard);
            var completion = CalendarDate.Normalize(DateTime.UtcNow);
            switch (kind)
            {
                case PersonalWorkKind.Assignment:
                    var assignment = await db.Assignments.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == access.TenantId);
                    if (assignment is null || (!teamBoard && !IsOwner(access, assignment.AssignedOwner)) ||
                        assignment.Status != expectedStatus)
                        return false;
                    if (assignment.Status == status) return true;
                    assignment.Status = status;
                    assignment.CompletionDate = status == "Completed" ? completion : null;
                    break;
                case PersonalWorkKind.Workorder:
                    var order = await db.Workorders.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == access.TenantId);
                    if (order is null || !IsOwner(access, order.AssignedEmployee) || order.Status != expectedStatus)
                        return false;
                    if (order.Status == status) return true;
                    order.Status = status;
                    order.CompletedDate = status == "Completed" ? completion : null;
                    break;
                case PersonalWorkKind.FollowUp:
                    var followUp = await db.FollowUpItems.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == access.TenantId
                        && (access.Admin || !x.IsConfidential));
                    if (followUp is null || !IsOwner(access, followUp.AssignedOwner) || followUp.Status != expectedStatus)
                        return false;
                    if (followUp.Status == status) return true;
                    followUp.Status = status;
                    break;
                default: throw new ArgumentException("Unknown task kind.");
            }
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        });
    }
}
