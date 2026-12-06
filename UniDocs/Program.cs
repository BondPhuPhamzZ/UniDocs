using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using UniDocs.Services;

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
                    options.EventsType = typeof(AccountSession);
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    // Local development runs on plain HTTP. Every other environment is served over HTTPS.
                    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                        ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                });
            builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
            builder.Services.AddScoped<AccountSession>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<LoginThrottle>();

            // These keys sign cookies and source image links. Without a persistent path, a new container signs everyone out.
            var dataProtection = builder.Services.AddDataProtection().SetApplicationName("UniDocs");
            if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
                dataProtection.PersistKeysToFileSystem(Directory.CreateDirectory(
                    Path.GetFullPath(keysPath, builder.Environment.ContentRootPath)));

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
            builder.Services.AddHttpClient(VnPaySettlement.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("UniDocs/1.0");
            }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            builder.Services.AddScoped<VnPaySettlement>();
            builder.Services.AddRateLimiter(RequestLimits.Configure);
            builder.Services.AddHealthChecks().AddCheck<ReadinessCheck>("ready");

            // Security Service
            builder.Services.AddSingleton<Services.SecurityService>();

            // Razor
            builder.Services.AddRazorPages();

            var app = builder.Build();

            await PrepareDatabaseAsync(app);

            // Middleware
            app.UseExceptionHandler("/Home/Error");
            if (!app.Environment.IsDevelopment())
            {
                app.UseHsts();
            }
            app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");


            app.Use(async (context, next) =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers.ContentSecurityPolicy = "frame-ancestors 'self'; object-src 'none'; base-uri 'self'";
                await next(context);
            });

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

            // "live" answers while the process runs. "ready" also needs the database and the file storage.
            app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
            app.MapHealthChecks("/health/ready");

            await app.RunAsync();
        }

        private static async Task PrepareDatabaseAsync(WebApplication app)
        {
            var logger = app.Services.GetRequiredService<ILogger<Program>>();
            const int attempts = 6;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var scope = app.Services.CreateScope();
                    await UniSeedData.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider);
                    return;
                }
                catch (SqlException ex) when (attempt < attempts && ex.Number < 50000)
                {
                    // A database container often needs longer to start than the application.
                    logger.LogWarning("The database is not ready (attempt {Attempt} of {Attempts}): {Reason}",
                        attempt, attempts, ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                catch (Exception ex)
                {
                    logger.LogCritical(ex, "The database could not be prepared. UniDocs cannot start.");
                    throw;
                }
            }
        }
    }
}
