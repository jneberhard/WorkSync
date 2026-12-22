using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using WorkSync.Data;
using WorkSync.Models;

namespace WorkSync.Services;

public sealed class MeetingService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AuthenticationStateProvider authenticationStateProvider)
{
    public static void ConfigureModel(ModelBuilder builder)
    {
        builder.Entity<MeetingSession>(entity =>
        {
            entity.ToTable("MeetingSessions");
            entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.TenantId, x.MeetingDate });
        });
        builder.Entity<MeetingAssignment>(entity =>
        {
            entity.ToTable("MeetingAssignments");
            entity.HasKey(x => new { x.MeetingId, x.AssignmentId });
            entity.HasOne<MeetingSession>().WithMany().HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Assignment).WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private async Task<int> AuthorizeAsync(ApplicationDbContext db)
    {
        var principal = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        return (await TenantAccess.RequireAsync(db, principal, "Admin", "Leader")).TenantId;
    }

    private static IQueryable<MeetingSession> Meetings(ApplicationDbContext db, int tenant) =>
        db.Set<MeetingSession>().Where(x => x.TenantId == tenant);

    private static async Task<MeetingSession> FindMeeting(ApplicationDbContext db, int tenant, int id) =>
        await Meetings(db, tenant).SingleOrDefaultAsync(x => x.Id == id)
        ?? throw new InvalidOperationException("Meeting not found.");

    public async Task<List<MeetingSession>> ListAsync()
    {
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        return await Meetings(db, tenant).AsNoTracking().OrderByDescending(x => x.MeetingDate)
            .ThenByDescending(x => x.Id).ToListAsync();
    }

    public async Task<int> SaveAsync(int? meetingId, MeetingDraft draft)
    {
        Validator.ValidateObject(draft, new ValidationContext(draft), true);
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        var meeting = meetingId.HasValue ? await FindMeeting(db, tenant, meetingId.Value) : new MeetingSession { TenantId = tenant };
        meeting.Title = draft.Title.Trim();
        meeting.MeetingDate = draft.MeetingDate;
        meeting.Agenda = draft.Agenda?.Trim() ?? "";
        meeting.Decisions = draft.Decisions?.Trim() ?? "";
        if (!meetingId.HasValue) db.Add(meeting);
        await db.SaveChangesAsync();
        return meeting.Id;
    }

    public async Task<List<AssignmentItem>> ActionsAsync(int meetingId)
    {
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        await FindMeeting(db, tenant, meetingId);
        return await (from link in db.Set<MeetingAssignment>()
                      join assignment in db.Assignments on link.AssignmentId equals assignment.Id
                      where link.TenantId == tenant && link.MeetingId == meetingId && assignment.TenantId == tenant
                      orderby assignment.DueDate, assignment.Title
                      select assignment).AsNoTracking().ToListAsync();
    }

    public async Task<MeetingChoices> ChoicesAsync()
    {
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        var members = await db.Members.AsNoTracking().Where(x => x.TenantId == tenant && x.ActiveStatus)
            .OrderBy(x => x.LastName).ToListAsync();
        var users = await db.Users.AsNoTracking().Where(x => x.TenantId == tenant && x.IsApproved && x.Email != null)
            .OrderBy(x => x.LastName).ToListAsync();
        var owners = members.Where(x => !string.IsNullOrWhiteSpace(x.Email) && x.Email.Length <= 100)
            .Select(x => new MeetingOwner(x.Email.Trim(), $"{x.FullName} ({x.Email})"))
            .Concat(users.Where(x => x.Email!.Length <= 100).Select(x => new MeetingOwner(x.Email!, $"{x.FirstName} {x.LastName} ({x.Email})")))
            .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).OrderBy(x => x.Label).ToList();
        var departments = members.Select(x => x.Department)
            .Concat(await db.Assignments.Where(x => x.TenantId == tenant).Select(x => x.Department).Distinct().ToListAsync())
            .Concat(await db.Workorders.Where(x => x.TenantId == tenant).Select(x => x.Department).Distinct().ToListAsync())
            .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 100).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        return new MeetingChoices(owners, departments);
    }

    public async Task AddActionAsync(int meetingId, MeetingActionDraft draft)
    {
        Validator.ValidateObject(draft, new ValidationContext(draft), true);
        if (draft.Priority is not ("Low" or "Medium" or "High"))
            throw new ValidationException("Choose a valid priority.");
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        await FindMeeting(db, tenant, meetingId);
        var assignment = new AssignmentItem
        {
            TenantId = tenant, Title = draft.Title.Trim(), Description = draft.Description.Trim(),
            AssignedOwner = draft.Owner.Trim(), Department = draft.Department.Trim(), Priority = draft.Priority,
            DueDate = draft.DueDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), Status = "Open"
        };
        // EF relationship fixup links the generated assignment ID in one atomic save.
        db.Add(new MeetingAssignment { TenantId = tenant, MeetingId = meetingId, Assignment = assignment });
        await db.SaveChangesAsync();
    }

    public async Task<int> CarryAsync(int sourceId, int targetId)
    {
        if (sourceId == targetId) throw new ValidationException("Choose a different meeting.");
        using var db = dbFactory.CreateDbContext();
        var tenant = await AuthorizeAsync(db);
        var source = await FindMeeting(db, tenant, sourceId);
        var target = await FindMeeting(db, tenant, targetId);
        if (source.MeetingDate > target.MeetingDate)
            throw new ValidationException("Carry items from an earlier meeting.");
        var ids = await (from link in db.Set<MeetingAssignment>()
                         join assignment in db.Assignments on link.AssignmentId equals assignment.Id
                         where link.TenantId == tenant && link.MeetingId == sourceId && assignment.TenantId == tenant &&
                               assignment.Status != "Completed" &&
                               !db.Set<MeetingAssignment>().Any(x => x.MeetingId == targetId && x.AssignmentId == assignment.Id)
                         select assignment.Id).Distinct().ToListAsync();
        foreach (var id in ids) db.Add(new MeetingAssignment { TenantId = tenant, MeetingId = targetId, AssignmentId = id });
        await db.SaveChangesAsync();
        return ids.Count;
    }
}

public sealed class MeetingDraft
{
    [Required, StringLength(120)] public string Title { get; set; } = "";
    [Required] public DateOnly MeetingDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    [StringLength(8000)] public string Agenda { get; set; } = "";
    [StringLength(8000)] public string Decisions { get; set; } = "";
}
public sealed class MeetingActionDraft
{
    [Required, StringLength(100)] public string Title { get; set; } = "";
    [Required, StringLength(500)] public string Description { get; set; } = "";
    [Required, StringLength(100)] public string Owner { get; set; } = "";
    [Required, StringLength(100)] public string Department { get; set; } = "";
    [Required] public DateOnly DueDate { get; set; } = DateOnly.FromDateTime(DateTime.Today.AddDays(7));
    [Required] public string Priority { get; set; } = "Medium";
}
public sealed record MeetingOwner(string Value, string Label);
public sealed record MeetingChoices(List<MeetingOwner> Owners, List<string> Departments);
