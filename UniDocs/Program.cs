using Microsoft.AspNetCore.Connections;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using UniDocs.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Threading.Tasks;
using System.Globalization;
using System.Threading.RateLimiting;

namespace UniDocs
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            if (builder.Environment.IsDevelopment())
            {
                var localTools = new ConfigurationBuilder().SetBasePath(builder.Environment.ContentRootPath)
                    .AddJsonFile("appsettings.Local.json", optional: true).Build();
                builder.Configuration.AddInMemoryCollection(localTools.GetSection("PdfTools").AsEnumerable());
            }

            // Database
            builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

            // Cookie
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options =>
                {
                    options.LoginPath = "/Account/Login"; 
                    options.AccessDeniedPath = "/Account/Login";
                });

            builder.Services.AddControllersWithViews();
            builder.Services.AddSingleton<Services.DocumentUploadFile>();
            builder.Services.AddSingleton<Services.PdfImageTools>();
            builder.Services.AddSingleton<Services.DocumentCoverService>();
            builder.Services.AddSingleton<Services.DocumentSourceImages>();
            builder.Services.AddSingleton<Services.DocumentStudyService>();
            builder.Services.AddHttpClient("Gemini", client =>
            {
                client.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
                client.Timeout = TimeSpan.FromSeconds(35);
            }).RedactLoggedHeaders(new[] { "x-goog-api-key" })
              .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.OnRejected = (context, _) =>
                {
                    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                        context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds))
                            .ToString(CultureInfo.InvariantCulture);
                    return ValueTask.CompletedTask;
                };
                options.AddFixedWindowLimiter("study", limit =>
                {
                    limit.Window = TimeSpan.FromMinutes(1);
                    limit.PermitLimit = 60;
                });
                options.AddFixedWindowLimiter("study-source-image", limit =>
                {
                    limit.Window = TimeSpan.FromMinutes(1);
                    limit.PermitLimit = 120;
                });
            });

            // Security Service
            builder.Services.AddSingleton<Services.SecurityService>();

            // Razor
            builder.Services.AddRazorPages();

            var app = builder.Build();

            // Seed data
            using (var scope = app.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                try
                {
                    var context = services.GetRequiredService<AppDbContext>();
                    await UniSeedData.SeedAsync(context, services);
                }
                catch (Exception ex)
                {
                    var logger = services.GetRequiredService<ILogger<Program>>();
                    logger.LogError(ex, "Đã xảy ra lỗi khi Seed Data!");
                }
            }


            // Middlleware
            app.UseExceptionHandler("/Home/Error");
            if (!app.Environment.IsDevelopment())
            {
                app.UseHsts();
            }
            app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");


            app.Use(async (context, next) =>
            {
                // Legacy uploads are available only through the authorization checks in MVC.
                var path = Uri.UnescapeDataString(context.Request.Path.Value ?? "").Replace('\\', '/');
                var firstSegment = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (string.Equals(firstSegment?.TrimEnd('.', ' '), "uploads", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await next(context);
            });
            app.UseStaticFiles();


            app.UseRouting();

            //
            app.UseAuthentication();
            app.UseRateLimiter();

            app.UseAuthorization();

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");
            app.MapRazorPages();

            app.Run();
        }
    }
}
