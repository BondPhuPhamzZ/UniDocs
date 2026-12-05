using Microsoft.Extensions.Diagnostics.HealthChecks;
using UniDocs.Data;

namespace UniDocs.Services;

/// <summary>Reports whether this instance can serve requests: database reachable and file storage writable.</summary>
public sealed class ReadinessCheck(AppDbContext db, DocumentUploadFile files) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token = default)
    {
        if (!await db.Database.CanConnectAsync(token)) return HealthCheckResult.Unhealthy("Database unavailable.");
        try { files.CheckWritable(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return HealthCheckResult.Unhealthy("Document storage is not writable.", ex);
        }
        return HealthCheckResult.Healthy();
    }
}
