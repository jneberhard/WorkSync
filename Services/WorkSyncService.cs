using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;
using WorkSync.Models;

namespace WorkSync.Services;

// Service class responsible for handling all database operations
// related to Workorders, Assignments, Follow-Ups, and Members.
public class WorkSyncService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AuthenticationStateProvider authenticationStateProvider,
    IHttpContextAccessor httpContextAccessor) : IDisposable
{
    private async Task<TenantAccess.Access> RequireAccessAsync(ApplicationDbContext db, params string[] roles)
    {
        var user = httpContextAccessor.HttpContext?.User ??
            (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        return await TenantAccess.RequireAsync(db, user, roles);
    }

    // DbContexts are created per operation to prevent concurrent component calls from
    // sharing tracked entities or a stale tenant/role across interactive circuit events.
    public void Dispose() { }

    // =========================
    // WORKORDERS CRUD
    // =========================

    // Retrieve all workorders from the database
    public async Task<List<Workorder>> GetWorkordersAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        return await db.Workorders.Where(item => item.TenantId == tenantId).ToListAsync();
    }

    // Add a new workorder
    public async Task AddWorkorderAsync(Workorder workorder)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        workorder.TenantId = access.TenantId;
        workorder.Id = 0;
        workorder.CreatedDate = CalendarDate.Normalize(workorder.CreatedDate);
        workorder.DueDate = CalendarDate.Normalize(workorder.DueDate);
        workorder.CompletedDate = CalendarDate.Normalize(workorder.CompletedDate);
        db.Workorders.Add(workorder);
        await db.SaveChangesAsync();
    }

    // Update an existing workorder
    public async Task UpdateWorkorderAsync(Workorder workorder)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var existingWorkorder = await db.Workorders
            .SingleOrDefaultAsync(item => item.Id == workorder.Id && item.TenantId == tenantId);

        if (existingWorkorder != null)
        {
            existingWorkorder.Title = workorder.Title;
            existingWorkorder.Department = workorder.Department;
            existingWorkorder.AssignedEmployee = workorder.AssignedEmployee;
            existingWorkorder.Status = workorder.Status;
            existingWorkorder.NeedsFollowUp = workorder.NeedsFollowUp;
            existingWorkorder.CreatedDate = CalendarDate.Normalize(workorder.CreatedDate);
            existingWorkorder.DueDate = CalendarDate.Normalize(workorder.DueDate);
            existingWorkorder.CompletedDate = CalendarDate.Normalize(workorder.CompletedDate);
            existingWorkorder.Notes = workorder.Notes;

            await db.SaveChangesAsync();
        }
    }

    // Delete a workorder by ID
    public async Task DeleteWorkorderAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var workorder = await db.Workorders
            .SingleOrDefaultAsync(item => item.Id == id && item.TenantId == tenantId);

        if (workorder != null)
        {
            db.Workorders.Remove(workorder);
            await db.SaveChangesAsync();
        }
    }


    // =========================
    // ASSIGNMENTS CRUD
    // =========================

    // Retrieve all assignments
    public async Task<List<AssignmentItem>> GetAssignmentsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        return await db.Assignments.Where(item => item.TenantId == tenantId).ToListAsync();
    }

    // Retrieve a single assignment by ID
    public async Task<AssignmentItem?> GetAssignmentByIdAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        return await db.Assignments
            .SingleOrDefaultAsync(item => item.Id == id && item.TenantId == tenantId);
    }

    // Add a new assignment
    public async Task AddAssignmentAsync(AssignmentItem assignment)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        assignment.TenantId = access.TenantId;
        assignment.Id = 0;
        assignment.DueDate = CalendarDate.Normalize(assignment.DueDate);
        assignment.CompletionDate = CalendarDate.Normalize(assignment.CompletionDate);
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();
    }

    // Update an existing assignment
    public async Task UpdateAssignmentAsync(AssignmentItem assignment)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var existingAssignment = await db.Assignments
            .SingleOrDefaultAsync(item => item.Id == assignment.Id && item.TenantId == tenantId);

        if (existingAssignment != null)
        {
            existingAssignment.Title = assignment.Title;
            existingAssignment.Description = assignment.Description;
            existingAssignment.AssignedOwner = assignment.AssignedOwner;
            existingAssignment.Department = assignment.Department;
            existingAssignment.DueDate = CalendarDate.Normalize(assignment.DueDate);
            existingAssignment.Priority = assignment.Priority;
            existingAssignment.Status = assignment.Status;
            existingAssignment.Notes = assignment.Notes;
            existingAssignment.CompletionDate = CalendarDate.Normalize(assignment.CompletionDate);

            await db.SaveChangesAsync();
        }
    }

    // Delete an assignment by ID
    public async Task DeleteAssignmentAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var assignment = await db.Assignments
            .SingleOrDefaultAsync(item => item.Id == id && item.TenantId == tenantId);

        if (assignment != null)
        {
            db.Assignments.Remove(assignment);
            await db.SaveChangesAsync();
        }
    }

    // =========================
    // FOLLOW UPS CRUD
    // =========================

    // Retrieve all follow-up items
    public async Task<List<FollowUpItem>> GetFollowUpsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var isAdmin = access.Role == "Admin";
        return await db.FollowUpItems
            .Where(item =>
                item.TenantId == tenantId &&
                (isAdmin || !item.IsConfidential))
            .ToListAsync();
    }

    // Retrieve a follow-up item by ID
    public async Task<FollowUpItem?> GetFollowUpByIdAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var isAdmin = access.Role == "Admin";
        return await db.FollowUpItems
            .SingleOrDefaultAsync(item =>
                item.Id == id &&
                item.TenantId == tenantId &&
                (isAdmin || !item.IsConfidential));
    }

    // Add a new follow-up item
    public async Task AddFollowUpAsync(FollowUpItem followUp)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        followUp.TenantId = access.TenantId;
        followUp.Id = 0;
        followUp.MeetingDate = CalendarDate.Normalize(followUp.MeetingDate);
        followUp.DueDate = CalendarDate.Normalize(followUp.DueDate);
        if (access.Role != "Admin")
        {
            followUp.IsConfidential = false;
        }
        db.FollowUpItems.Add(followUp);
        await db.SaveChangesAsync();
    }

    // Update an existing follow-up item
    public async Task UpdateFollowUpAsync(FollowUpItem followUp)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var isAdmin = access.Role == "Admin";
        var existingFollowUp = await db.FollowUpItems
            .SingleOrDefaultAsync(item =>
                item.Id == followUp.Id &&
                item.TenantId == tenantId &&
                (isAdmin || !item.IsConfidential));

        if (existingFollowUp != null)
        {
            existingFollowUp.MeetingDate = CalendarDate.Normalize(followUp.MeetingDate);
            existingFollowUp.FollowUpItemTitle = followUp.FollowUpItemTitle;
            existingFollowUp.AssignedOwner = followUp.AssignedOwner;
            existingFollowUp.RelatedProject = followUp.RelatedProject;
            existingFollowUp.DueDate = CalendarDate.Normalize(followUp.DueDate);
            existingFollowUp.Status = followUp.Status;
            existingFollowUp.IsConfidential = isAdmin && followUp.IsConfidential;
            existingFollowUp.CompletionNotes = followUp.CompletionNotes;

            await db.SaveChangesAsync();
        }
    }

    // Delete a follow-up item by ID
    public async Task DeleteFollowUpAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var isAdmin = access.Role == "Admin";
        var followUp = await db.FollowUpItems
            .SingleOrDefaultAsync(item =>
                item.Id == id &&
                item.TenantId == tenantId &&
                (isAdmin || !item.IsConfidential));

        if (followUp != null)
        {
            db.FollowUpItems.Remove(followUp);
            await db.SaveChangesAsync();
        }
    }

    // =========================
    // MEMBERS
    // =========================

    // Retrieve all work members
    public async Task<List<Member>> GetMembersAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader", "Viewer");
        var members = await db.Members.AsNoTracking()
            .Where(item => item.TenantId == access.TenantId).ToListAsync();
        if (access.Role == "Viewer")
            foreach (var member in members) member.ActiveStatus = true;
        return members;
    }

    // Retrieve a single work member by ID
    public async Task<Member?> GetMemberByIdAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader", "Viewer");
        var member = await db.Members.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && item.TenantId == access.TenantId);
        if (member != null && access.Role == "Viewer") member.ActiveStatus = true;
        return member;
    }

    // Add a new work member
    public async Task AddMemberAsync(Member member)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        member.TenantId = access.TenantId;
        member.Id = 0;
        db.Members.Add(member);
        await db.SaveChangesAsync();
    }

    // Update an existing work member
    public async Task UpdateMemberAsync(Member member)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var existingMember = await db.Members
            .SingleOrDefaultAsync(item => item.Id == member.Id && item.TenantId == tenantId);

        if (existingMember != null)
        {
            existingMember.FirstName = member.FirstName;
            existingMember.LastName = member.LastName;
            existingMember.Email = member.Email;
            existingMember.Phone = member.Phone;
            existingMember.Department = member.Department;
            existingMember.CurrentWorkorder = member.CurrentWorkorder;
            existingMember.AvailabilityNotes = member.AvailabilityNotes;
            existingMember.ActiveStatus = member.ActiveStatus;

            await db.SaveChangesAsync();
        }
    }

    // Delete a work member by ID
    public async Task DeleteMemberAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var access = await RequireAccessAsync(db, "Admin", "Leader");
        var tenantId = access.TenantId;
        var member = await db.Members
            .SingleOrDefaultAsync(item => item.Id == id && item.TenantId == tenantId);

        if (member != null)
        {
            db.Members.Remove(member);
            await db.SaveChangesAsync();
        }
    }
}
