using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WorkSync.Models;

namespace WorkSync.Services;

/// <summary>
/// Appends audit entries in the same SaveChanges transaction as tracked business data.
/// No passwords, keys, contact info, free-form notes, descriptions or decision text are copied.
/// </summary>
public sealed class ActivityAuditInterceptor(
    IHttpContextAccessor httpContextAccessor,
    AuthenticationStateProvider authenticationStateProvider) : SaveChangesInterceptor
{
    private async Task<ClaimsPrincipal?> GetActorAsync()
    {
        try
        {
            var state = await authenticationStateProvider.GetAuthenticationStateAsync();
            if (state.User.Identity?.IsAuthenticated == true) return state.User;
        }
        catch (InvalidOperationException)
        {
            // There is no Blazor circuit for a regular HTTP request/background operation.
        }
        return httpContextAccessor.HttpContext?.User;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } db)
        {
            db.ChangeTracker.DetectChanges();
            var changes = BusinessChanges(db);
            if (changes.Length > 0)
                AppendAudit(db, changes, await GetActorAsync());
        }
        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } db)
        {
            db.ChangeTracker.DetectChanges();
            // A synchronous save cannot safely await circuit authentication. Require the
            // supported async save path for actual business writes rather than misattribute them.
            if (httpContextAccessor.HttpContext?.User.Identity?.IsAuthenticated == true && BusinessChanges(db).Length > 0)
                throw new InvalidOperationException("Business changes must be saved asynchronously for activity history.");
        }
        return result;
    }

    private static EntityEntry[] BusinessChanges(DbContext db) =>
        db.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => ItemType(e) is not null)
            .ToArray();

    private static string? ItemType(EntityEntry entry) => entry.Entity switch
    {
        AssignmentItem => "Assignment",
        Workorder => "Workorder",
        FollowUpItem => "Follow-up",
        Member => "Employee",
        _ => entry.Metadata.ClrType.Name switch
        {
            "Meeting" or "MeetingSession" => "Meeting",
            "MeetingAgendaItem" or "MeetingItem" or "MeetingActionItem" or "MeetingAssignment" => "Meeting action",
            _ => null
        }
    };

    private static void AppendAudit(DbContext db, EntityEntry[] entries, ClaimsPrincipal? actor)
    {
        var actorId = actor?.FindFirstValue(ClaimTypes.NameIdentifier);
        var actorName = actor?.Identity?.Name ?? actor?.FindFirstValue(ClaimTypes.Email);
        var authenticated = actor?.Identity?.IsAuthenticated == true;
        var actorTenant = actor?.FindFirstValue("tenant_id");
        if (!authenticated) return;

        // A previous save may have failed without accepting changes. Replace its
        // unsaved audit rows when retrying rather than duplicating them.
        foreach (var pending in db.ChangeTracker.Entries<ActivityEntry>()
            .Where(e => e.State == EntityState.Added).ToArray())
            pending.State = EntityState.Detached;

        foreach (var entry in entries)
        {
            if (entry.Metadata.FindProperty("TenantId") is null ||
                entry.Property("TenantId").CurrentValue is not int tenantId || tenantId <= 0)
                throw new InvalidOperationException("A tenant is required to audit business changes.");

            if (authenticated && !actor!.IsInRole("SuperUser") &&
                (!int.TryParse(actorTenant, out var selectedTenant) || selectedTenant != tenantId))
                throw new UnauthorizedAccessException("This business change belongs to another company.");

            var type = ItemType(entry)!;
            var id = entry.Metadata.FindProperty("Id") is not null &&
                !entry.Property("Id").IsTemporary && entry.Property("Id").CurrentValue is int itemId && itemId > 0
                    ? itemId : (int?)null;
            var action = entry.State switch
            {
                EntityState.Added => "Created",
                EntityState.Deleted => "Deleted",
                _ => "Updated"
            };
            var description = entry.State == EntityState.Modified
                ? DescribeChanges(entry)
                : action == "Created" ? "Record added" : "Record removed";
            if (entry.State == EntityState.Modified && string.IsNullOrEmpty(description)) continue;

            // Limit contents to display identifiers, not descriptions/notes or
            // personal contact information. Historic follow-ups are admin-only even
            // if a record only becomes confidential later.
            var label = entry.Entity switch
            {
                AssignmentItem assignment => assignment.Title,
                Workorder workorder => workorder.Title,
                Member employee => employee.FullName,
                _ when type == "Meeting" && entry.Metadata.FindProperty("Title") is not null =>
                    entry.Property("Title").CurrentValue as string ?? "",
                _ when entry.Metadata.ClrType.Name == "MeetingAssignment" &&
                    !entry.Property("MeetingId").IsTemporary && !entry.Property("AssignmentId").IsTemporary =>
                    $"Meeting {entry.Property("MeetingId").CurrentValue}; assignment {entry.Property("AssignmentId").CurrentValue}",
                _ => ""
            };
            db.Set<ActivityEntry>().Add(new ActivityEntry
            {
                TenantId = tenantId,
                ActorId = Truncate(actorId ?? "", 450),
                ActorName = Truncate(actorName ?? (authenticated ? "Authenticated user" : "System"), 256),
                OccurredAtUtc = DateTime.UtcNow,
                ItemType = type, ItemId = id, ItemLabel = Truncate(label, 160),
                Action = action, Changes = Truncate(description, 400),
                AdminOnly = type == "Follow-up"
            });
        }
    }

    private static string DescribeChanges(EntityEntry entry)
    {
        var fields = new List<string>();
        foreach (var property in entry.Properties.Where(p => p.IsModified &&
                     !Equals(p.OriginalValue, p.CurrentValue)))
        {
            var name = property.Metadata.Name;
            if (name is "TenantId" or "Id") continue;
            // Status transitions are safe only if both values are known statuses.
            if (name == "Status" &&
                property.OriginalValue is string oldStatus && property.CurrentValue is string newStatus &&
                IsKnownStatus(oldStatus) && IsKnownStatus(newStatus))
            {
                fields.Add($"Status: {oldStatus} → {newStatus}");
                continue;
            }
            fields.Add(name switch
            {
                "AssignedOwner" or "AssignedEmployee" => "Owner",
                "DueDate" => "Due date",
                "MeetingDate" => "Meeting date",
                "CompletionDate" or "CompletedDate" => "Completion date",
                "ActiveStatus" => "Active status",
                "IsConfidential" => "Confidentiality",
                "Email" or "Phone" => "Contact details",
                "FirstName" or "LastName" => "Name",
                _ => name
            });
        }
        return string.Join(", ", fields.Distinct());
    }

    private static bool IsKnownStatus(string value) => value is "Open" or "In Progress" or "Completed";
    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
