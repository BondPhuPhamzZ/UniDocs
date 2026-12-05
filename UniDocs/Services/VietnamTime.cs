namespace UniDocs.Services;

/// <summary>
/// Business dates (VIP expiry, daily quotas, displayed dates) always use Vietnam time,
/// whatever time zone the server or container runs in. Vietnam has no daylight saving time.
/// </summary>
public static class VietnamTime
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    public static DateTime Now => DateTime.SpecifyKind(DateTime.UtcNow + Offset, DateTimeKind.Unspecified);

    public static DateTime FromUtc(DateTime utc) => DateTime.SpecifyKind(utc + Offset, DateTimeKind.Unspecified);
}
