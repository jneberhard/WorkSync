using System.ComponentModel.DataAnnotations;

namespace WorkSync.Models;

public sealed class MeetingSession
{
    public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, StringLength(120)]
    public string Title { get; set; } = "";
    public DateOnly MeetingDate { get; set; }
    [StringLength(8000)]
    public string Agenda { get; set; } = "";
    [StringLength(8000)]
    public string Decisions { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

// References the same assignment rather than copying it. Its current status is
// therefore consistent across meeting history, the board and assignment list.
public sealed class MeetingAssignment
{
    public int TenantId { get; set; }
    public int MeetingId { get; set; }
    public int AssignmentId { get; set; }
    public AssignmentItem? Assignment { get; set; }
}
