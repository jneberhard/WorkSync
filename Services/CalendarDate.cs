namespace WorkSync.Services;

/// <summary>Represents a calendar day as midnight UTC for existing PostgreSQL timestamptz columns.
/// Do not convert via the browser/server time zone: a deadline chosen as December 29 must remain December 29.
/// </summary>
public static class CalendarDate
{
    public static DateTime Normalize(DateTime date) => DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
    public static DateTime? Normalize(DateTime? date) => date.HasValue ? Normalize(date.Value) : null;
}
