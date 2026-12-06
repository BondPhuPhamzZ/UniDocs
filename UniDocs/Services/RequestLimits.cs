using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace UniDocs.Services;

internal static class RequestLimits
{
    public const string SignIn = "sign-in";
    public const string Upload = "upload";
    public const string Payment = "payment";
    public const string Study = "study";
    public const string StudySourceImage = "study-source-image";

    // Each limit applies to one account, or to one address for visitors, so one person cannot block the others.
    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = (context, _) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds))
                    .ToString(CultureInfo.InvariantCulture);
            return ValueTask.CompletedTask;
        };
        options.AddPolicy(SignIn, context => PerMinute("ip:" + Address(context), 20));
        options.AddPolicy(Upload, context => PerMinute(Client(context), 10));
        options.AddPolicy(Payment, context => PerMinute(Client(context), 10));
        options.AddPolicy(Study, context => PerMinute(Client(context), 15));
        options.AddPolicy(StudySourceImage, context => PerMinute(Client(context), 120));

        // Keeps the total number of AI requests of this process within the provider budget.
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == Study
                ? PerMinute("all-study-requests", 60)
                : RateLimitPartition.GetNoLimiter(""));
    }

    public static string Address(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string Client(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } id ? "user:" + id : "ip:" + Address(context);

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = permits
        });
}
