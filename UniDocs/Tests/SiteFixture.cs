using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniDocs.Data;
using UniDocs.Models;
using UniDocs.Models.Enums;
using UniDocs.Services;

namespace UniDocs.Tests;

/// <summary>Runs against LocalDB on Windows, or against the server in UNIDOCS_TEST_SQL (used by CI).</summary>
public sealed class SqlFactAttribute : FactAttribute
{
    public SqlFactAttribute()
    {
        if (TestDatabase.Server is null) Skip = "Set UNIDOCS_TEST_SQL to a SQL Server connection string.";
    }
}

internal static class TestDatabase
{
    public static readonly string? Server =
        Environment.GetEnvironmentVariable("UNIDOCS_TEST_SQL") is { Length: > 0 } configured ? configured
        : OperatingSystem.IsWindows() ? @"Server=(localdb)\mssqllocaldb;Trusted_Connection=True" : null;

    public static string NewConnectionString() => new SqlConnectionStringBuilder(Server)
    {
        InitialCatalog = "UniDocsTest_" + Guid.NewGuid().ToString("N"),
        MultipleActiveResultSets = true
    }.ConnectionString;

    public static AppDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connection).Options);
}

/// <summary>The real application with its own database and storage, and a stand-in for the VNPay API.</summary>
public sealed class SiteFixture : WebApplicationFactory<Program>
{
    public const string Password = "correct horse";
    public const string Merchant = "TESTCODE";
    public const string Secret = "integration-only";
    private readonly string connection = TestDatabase.NewConnectionString();
    private readonly string passwordHash = new SecurityService().HashPassword(Password);
    private int nextAddress;

    public string StorageRoot { get; } = Path.Combine(Path.GetTempPath(), "unidocs-site-" + Guid.NewGuid().ToString("N"));
    internal Func<HttpRequestMessage, string, string>? VnPayReply { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Not Development, so tests never load the secrets of the developer.
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connection);
        builder.UseSetting("DocumentStorage:Root", Path.Combine(StorageRoot, "documents"));
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(StorageRoot, "keys"));
        builder.UseSetting("VnPay:TmnCode", Merchant);
        builder.UseSetting("VnPay:HashSecret", Secret);
        builder.UseSetting("VnPay:PublicBaseUrl", "https://localhost");
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, ClientAddressFilter>();
            services.AddHttpClient(VnPaySettlement.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new VnPayStub(this));
        });
    }

    /// <summary>A separate visitor with its own cookies and network address.</summary>
    public Browser NewBrowser()
    {
        int number = Interlocked.Increment(ref nextAddress);
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Address", $"10.0.{number / 250}.{number % 250 + 1}");
        return new Browser(client);
    }

    public async Task<User> AddUser(RoleEnum role = RoleEnum.Student)
    {
        var user = new User
        {
            FirstName = "Test",
            LastName = "User",
            Email = Guid.NewGuid().ToString("N") + "@example.test",
            PasswordHash = passwordHash,
            Role = role
        };
        await Db(async db => { db.Users.Add(user); return await db.SaveChangesAsync(); });
        return user;
    }

    public async Task<Browser> SignIn(User user)
    {
        var browser = NewBrowser();
        var response = await browser.Login(user.Email, Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    internal async Task<T> Db<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task<User> Reload(User user) => Db(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id));

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing || TestDatabase.Server is null) return;
        using (var db = TestDatabase.Open(connection)) db.Database.EnsureDeleted();
        if (Directory.Exists(StorageRoot)) Directory.Delete(StorageRoot, recursive: true);
    }

    private sealed class ClientAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate proceed) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Address"], out var address))
                    context.Connection.RemoteIpAddress = address;
                return proceed(context);
            });
            next(app);
        };
    }

    private sealed class VnPayStub(SiteFixture site) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(site.VnPayReply!(request, body), System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}

public sealed partial class Browser(HttpClient client)
{
    public HttpClient Client => client;

    public Task<HttpResponseMessage> Get(string url) => client.GetAsync(url);

    public Task<HttpResponseMessage> Login(string email, string password, string query = "") =>
        Post("/Account/Login" + query, new() { ["Email"] = email, ["Password"] = password }, "/Account/Login");

    public async Task<HttpResponseMessage> Post(string url, Dictionary<string, string> fields, string formPage)
    {
        fields["__RequestVerificationToken"] = await Token(formPage);
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public async Task<HttpResponseMessage> Upload(byte[] file, string name, int courseId, string? token = null)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(token ?? await Token("/Document/Upload")), "__RequestVerificationToken" },
            { new StringContent("Notes"), "Title" },
            { new StringContent(courseId.ToString()), "CourseId" },
            { new StringContent("Khác"), "DocType" },
            { new ByteArrayContent(file), "uploadedFile", name }
        };
        return await client.PostAsync("/Document/Upload", form);
    }

    public async Task<string> Token(string page) =>
        TokenField().Match(await client.GetStringAsync(page)).Groups[1].Value;

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenField();
}
