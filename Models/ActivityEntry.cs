using System.ComponentModel.DataAnnotations;

namespace WorkSync.Models;

/// <summary>Immutable, tenant-scoped record of a work item change.</summary>
public sealed class ActivityEntry
{
    public long Id { get; set; }
    public int TenantId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    [StringLength(450)] public string ActorId { get; set; } = "";
    [StringLength(256)] public string ActorName { get; set; } = "";
    [StringLength(40)] public string ItemType { get; set; } = "";
    public int? ItemId { get; set; }
    [StringLength(160)] public string ItemLabel { get; set; } = "";
    [StringLength(20)] public string Action { get; set; } = "";
    [StringLength(400)] public string Changes { get; set; } = "";
    public bool AdminOnly { get; set; }
}
