using UniDocs.Models;

namespace UniDocs.Services;

public static class DownloadQuota
{
    public const int VipDownloadsPerDay = 10;

    /// <summary>Uses a VIP download first, then a credit. Returns false when neither is left.</summary>
    public static bool TryUse(User user, DateTime now)
    {
        bool sameDay = user.LastDownloadDate?.Date == now.Date;
        if (user.VipExpirationDate > now && (!sameDay || user.DailyDownloadCount < VipDownloadsPerDay))
        {
            user.DailyDownloadCount = sameDay ? user.DailyDownloadCount + 1 : 1;
            user.LastDownloadDate = now;
            return true;
        }
        if (user.Credits <= 0) return false;
        user.Credits--;
        return true;
    }
}
