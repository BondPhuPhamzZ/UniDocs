using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using UniDocs.Models;
using UniDocs.Models.Enums;
using UniDocs.Services;

namespace UniDocs.Tests;

public sealed class SiteTests(SiteFixture site) : IClassFixture<SiteFixture>
{
    [SqlFact]
    public async Task PublicPagesHealthAndHeadersWork()
    {
        var visitor = site.NewBrowser();
        foreach (var page in new[] { "/", "/Course", "/Account/Login", "/Account/Register", "/Payment/Pricing", "/health/live", "/health/ready" })
        {
            var response = await visitor.Get(page);
            Assert.True(response.IsSuccessStatusCode, $"{page} returned {response.StatusCode}");
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.Get("/uploads/anything.pdf")).StatusCode);
        foreach (var page in new[] { "/Document/Detail/999999", "/Course/Detail/999999", "/Account/PublicProfile/999999" })
        {
            using var response = await visitor.Get(page);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("Error 404 - UniDocs", await response.Content.ReadAsStringAsync());
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(site.StorageRoot, "documents"), "*.probe"));
    }

    [SqlFact]
    public async Task LockingAnAccountEndsItsSession()
    {
        var user = await site.AddUser();
        var browser = await site.SignIn(user);
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/Account/Profile")).StatusCode);

        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));
        var locked = await admin.Post($"/Admin/Users?handler=ToggleLock&id={user.Id}", [], "/Admin/Users?q=" + user.Email);
        Assert.Equal(HttpStatusCode.Redirect, locked.StatusCode);

        var response = await browser.Get("/Account/Profile");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }

    [SqlFact]
    public async Task ChangingThePasswordSignsOutOtherDevicesOnly()
    {
        var user = await site.AddUser();
        var current = await site.SignIn(user);
        var other = await site.SignIn(user);
        await current.Post("/Account/ChangePassword", new()
        {
            ["CurrentPassword"] = SiteFixture.Password,
            ["NewPassword"] = "another good one",
            ["ConfirmNewPassword"] = "another good one"
        }, "/Account/Profile");

        Assert.Equal(HttpStatusCode.OK, (await current.Get("/Account/Profile")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await other.Get("/Account/Profile")).StatusCode);
    }

    [SqlFact]
    public async Task LosingTheAdminRoleEndsTheAdminSession()
    {
        var user = await site.AddUser(RoleEnum.Admin);
        var browser = await site.SignIn(user);
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/Admin/Dashboard")).StatusCode);
        await site.Db(db => db.Users.Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Role, RoleEnum.Student)));
        Assert.Equal(HttpStatusCode.Redirect, (await browser.Get("/Admin/Dashboard")).StatusCode);
    }

    [SqlFact]
    public async Task AdminPagesAcceptOnlyAdminsAndAnyPageNumber()
    {
        var student = await site.SignIn(await site.AddUser());
        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));
        foreach (var page in new[] { "Dashboard", "Users", "Courses", "Payments" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await student.Get("/Admin/" + page)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.Get($"/Admin/{page}?p=0")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.Get($"/Admin/{page}?p=9999")).StatusCode);
        }
        Assert.Contains("href=\"/Admin/Dashboard\"", await admin.Client.GetStringAsync("/"));
    }

    [SqlFact]
    public async Task SignInReturnsToLocalPagesOnlyAndPausesGuessing()
    {
        var user = await site.AddUser();
        var local = await site.NewBrowser().Login(user.Email, SiteFixture.Password, "?returnUrl=%2FDocument%2FUpload");
        Assert.Equal("/Document/Upload", local.Headers.Location!.ToString());
        var external = await site.NewBrowser().Login(user.Email, SiteFixture.Password, "?returnUrl=https%3A%2F%2Fevil.example");
        Assert.Equal("/", external.Headers.Location!.ToString());

        var guesser = site.NewBrowser();
        for (int i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.OK, (await guesser.Login(user.Email, "wrong")).StatusCode);
        var paused = await guesser.Login(user.Email, SiteFixture.Password);
        Assert.Contains("Too many failed attempts", await paused.Content.ReadAsStringAsync());
        await site.SignIn(user); // The owner is unaffected at another address.
    }

    [SqlFact]
    public async Task VisitorFormsReturnToTheirPageAfterSignIn()
    {
        var visitor = site.NewBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Document/SaveDocument");
        request.Headers.Referrer = new Uri("https://localhost/Document/Detail/7");
        var response = await visitor.Client.SendAsync(request);
        Assert.EndsWith("/Account/Login?ReturnUrl=%2FDocument%2FDetail%2F7", response.Headers.Location!.ToString());
    }

    [SqlFact]
    public async Task SignOutNeedsAFormPost()
    {
        var browser = await site.SignIn(await site.AddUser());
        await browser.Get("/Account/Logout");
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/Account/Profile")).StatusCode);
        await browser.Post("/Account/Logout", [], "/Account/Profile");
        Assert.Equal(HttpStatusCode.Redirect, (await browser.Get("/Account/Profile")).StatusCode);
    }

    [SqlFact]
    public async Task RegistrationValidatesOnTheServer()
    {
        var visitor = site.NewBrowser();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        Assert.Equal(HttpStatusCode.OK, (await Register(email, new string('a', 51), "long enough")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Register(email, "An", "short")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Register(email, "An", "long enough")).StatusCode);
        var repeated = await Register(email.ToUpperInvariant(), "An", "long enough");
        Assert.Contains("already in use", await repeated.Content.ReadAsStringAsync());

        Task<HttpResponseMessage> Register(string address, string name, string password) =>
            visitor.Post("/Account/Register", new()
            {
                ["FirstName"] = name, ["LastName"] = "Nguyễn", ["Email"] = address,
                ["Password"] = password, ["ConfirmPassword"] = password
            }, "/Account/Register");
    }

    [SqlFact]
    public async Task UploadRejectsFakesAndCopiesAndRewardsNewFilesOnly()
    {
        var owner = await site.AddUser();
        var browser = await site.SignIn(owner);
        int course = await CourseId();

        var fake = await browser.Upload("MZ not a pdf"u8.ToArray(), "virus.pdf", course);
        Assert.Contains("not a readable PDF", await fake.Content.ReadAsStringAsync());
        Assert.Equal(3, (await site.Reload(owner)).Credits);

        var pdf = TestFiles.Pdf("first " + owner.Email);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.Upload(pdf, "a.pdf", course)).StatusCode);
        Assert.Equal(5, (await site.Reload(owner)).Credits);

        var copy = await browser.Upload(pdf, "b.pdf", course);
        Assert.Contains("already in the library", await copy.Content.ReadAsStringAsync());

        // Removing and sharing the same file again is allowed, but earns nothing.
        int id = await site.Db(db => db.Documents.Where(d => d.UserId == owner.Id).Select(d => d.Id).SingleAsync());
        await browser.Post($"/Account/DeleteMyDocument/{id}", [], "/Account/Profile");
        Assert.Equal(HttpStatusCode.Redirect, (await browser.Upload(pdf, "a.pdf", course)).StatusCode);
        Assert.Equal(5, (await site.Reload(owner)).Credits);

        // A file removed by an administrator stays out.
        int second = await site.Db(db => db.Documents.Where(d => d.UserId == owner.Id).MaxAsync(d => d.Id));
        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));
        await admin.Post($"/Admin/Dashboard?handler=DeleteDocument&id={second}", [], "/Account/Profile");
        var blocked = await browser.Upload(pdf, "a.pdf", course);
        Assert.Contains("administrator removed this file", await blocked.Content.ReadAsStringAsync());

        // Every stored file belongs to a listed document. Rejected and deleted files leave nothing behind.
        var listed = await site.Db(db => db.Documents.Where(d => d.Status != DocumentStatusEnum.Deleted)
            .Select(d => d.FilePath).ToListAsync());
        Assert.All(Directory.GetFiles(Path.Combine(site.StorageRoot, "documents")),
            file => Assert.Contains("/uploads/" + Path.GetFileName(file), listed));
    }

    [SqlFact]
    public async Task SearchIgnoresAccentsRanksTitlesAndTreatsWildcardsAsText()
    {
        var owner = await site.AddUser();
        var code = "TK" + owner.Id;
        int courseId = await site.Db(async db =>
        {
            var course = new Course { CourseCode = code, CourseName = "Đại số tuyến tính" };
            Document Add(string title, string description) => new()
            {
                Title = title, Description = description, FilePath = "/uploads/none.pdf",
                UserId = owner.Id, Course = course, Status = DocumentStatusEnum.Approved
            };
            db.Documents.AddRange(Add("Đề thi giữa kỳ", ""), Add("Bài tập", "Trích đề thi giữa kỳ"), Add("Đạt 100% điểm_A [mới]", ""));
            await db.SaveChangesAsync();
            return course.Id;
        });

        Assert.Equal(["Đề thi giữa kỳ", "Bài tập"], await Find("de thi GIUA ky"));
        Assert.Equal(["Đề thi giữa kỳ", "Bài tập"], await Find("đề  thi giữa"));
        Assert.Equal(["Đạt 100% điểm_A [mới]"], await Find("100% diem_a [moi"));
        Assert.Empty(await Find("1%0"));
        Assert.Empty(await Find("diemXa"));
        Assert.Empty(await Find("' OR 1=1 --"));

        var visitor = site.NewBrowser();
        Assert.Contains($"/Course/Detail/{courseId}\"", await visitor.Client.GetStringAsync("/Course/Search?query=" + code.ToLowerInvariant()));

        // Renaming a course must also change what the search finds.
        await site.Db(async db =>
        {
            (await db.Courses.SingleAsync(c => c.Id == courseId)).CourseName = "Giải tích " + owner.Id;
            return await db.SaveChangesAsync();
        });
        Assert.Contains($"/Course/Detail/{courseId}\"", await visitor.Client.GetStringAsync("/Course?query=giai+tich+" + owner.Id));
        Assert.False(await site.Db(db => LibrarySearch.MatchCourses(db.Courses, "đại số").AnyAsync(c => c.Id == courseId)));

        Task<List<string>> Find(string query) => site.Db(db => LibrarySearch.RankDocuments(
            LibrarySearch.MatchDocuments(db.Documents.Where(d => d.CourseId == courseId), query), query).Select(d => d.Title).ToListAsync());
    }

    [SqlFact]
    public async Task UploadRewardsAreLimitedPerDay()
    {
        var owner = await site.AddUser();
        var browser = await site.SignIn(owner);
        int course = await CourseId();
        for (int i = 0; i < 6; i++)
            Assert.Equal(HttpStatusCode.Redirect,
                (await browser.Upload(TestFiles.Pdf($"{i} {owner.Email}"), "a.pdf", course)).StatusCode);
        Assert.Equal(3 + 5 * 2, (await site.Reload(owner)).Credits);

        await site.Db(async db =>
        {
            for (int i = 0; i < 14; i++)
                db.Documents.Add(new Document { Title = "x", FilePath = "/uploads/none.pdf", UserId = owner.Id, CourseId = course });
            return await db.SaveChangesAsync();
        });
        var full = await browser.Upload(TestFiles.Pdf("last " + owner.Email), "a.pdf", course);
        Assert.Contains("up to 20 documents a day", await full.Content.ReadAsStringAsync());
    }

    [SqlFact]
    public async Task SameFileFromSeveralAccountsAtOnceIsListedOnce()
    {
        var users = new[] { await site.AddUser(), await site.AddUser(), await site.AddUser(), await site.AddUser() };
        var browsers = await Task.WhenAll(users.Select(site.SignIn));
        var tokens = await Task.WhenAll(browsers.Select(b => b.Token("/Document/Upload")));
        int course = await CourseId();
        var pdf = TestFiles.Pdf("race " + Guid.NewGuid());

        var results = await Task.WhenAll(browsers.Select((b, i) => b.Upload(pdf, "a.pdf", course, token: tokens[i])));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Redirect);
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        var credits = await Task.WhenAll(users.Select(async u => (await site.Reload(u)).Credits));
        Assert.Equal([3, 3, 3, 5], credits.Order());
    }

    [SqlFact]
    public async Task SimultaneousDownloadsNeverOverspendCredits()
    {
        var owner = await site.AddUser();
        var browser = await site.SignIn(owner);
        var pdf = TestFiles.Pdf("download " + owner.Email);
        await browser.Upload(pdf, "a.pdf", await CourseId());
        var document = await site.Db(db => db.Documents.AsNoTracking().SingleAsync(d => d.UserId == owner.Id));
        var token = await browser.Token("/Account/Profile");

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/Document/Download/{document.Id}")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token })
            };
            request.Headers.Accept.ParseAdd("application/octet-stream");
            var response = await browser.Client.SendAsync(request);
            return (response.StatusCode, Body: await response.Content.ReadAsByteArrayAsync());
        }));

        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.OK && r.Body.SequenceEqual(pdf)));
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(0, (await site.Reload(owner)).Credits);
        Assert.Equal(5, await site.Db(db =>
            db.Documents.Where(d => d.Id == document.Id).Select(d => d.DownloadCount).SingleAsync()));
    }

    [SqlFact]
    public async Task ThreeReportsHideADocumentFromOtherReaders()
    {
        var owner = await site.AddUser();
        var ownerBrowser = await site.SignIn(owner);
        await ownerBrowser.Upload(TestFiles.Pdf("reported " + owner.Email), "a.pdf", await CourseId());
        int id = await site.Db(db => db.Documents.Where(d => d.UserId == owner.Id).Select(d => d.Id).SingleAsync());
        for (int i = 0; i < 3; i++)
        {
            var reporter = await site.SignIn(await site.AddUser());
            await reporter.Post("/Document/Report",
                new() { ["DocumentId"] = id.ToString(), ["Reason"] = "Incorrect content" }, $"/Document/Detail/{id}");
        }
        Assert.Equal(HttpStatusCode.NotFound, (await site.NewBrowser().Get($"/Document/Detail/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerBrowser.Get($"/Document/Detail/{id}")).StatusCode);

        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));
        int report = await site.Db(db => db.Reports.Where(r => r.DocumentId == id).Select(r => r.Id).FirstAsync());
        await admin.Post($"/Admin/Dashboard?handler=DismissReport&id={report}", [], "/Admin/Dashboard");
        Assert.Equal(HttpStatusCode.OK, (await site.NewBrowser().Get($"/Document/Detail/{id}")).StatusCode);
    }

    [SqlFact]
    public async Task PricingShowsPaymentAvailability()
    {
        const string unavailable = "Payment is temporarily unavailable";
        using var unconfiguredSite = site.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["VnPay:TmnCode"] = "",
                    ["VnPay:HashSecret"] = ""
                })));
        var options = new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        };
        using var configured = site.CreateClient(options);
        using var unconfigured = unconfiguredSite.CreateClient(options);

        foreach (var (client, available) in new[] { (configured, true), (unconfigured, false) })
        {
            var html = await client.GetStringAsync("/Payment/Pricing");
            if (available)
                Assert.DoesNotContain(unavailable, html);
            else
                Assert.Contains(unavailable, html);

            var buttons = Regex.Matches(html, @"<button\b(?<attributes>[^>]*)>\s*Buy Now\s*</button>");
            Assert.Equal(3, buttons.Count);
            Assert.All(buttons, button =>
                Assert.Equal(!available, Regex.IsMatch(button.Groups["attributes"].Value, @"\sdisabled(?=\s|=|$)")));
        }
    }

    [SqlFact]
    public async Task CreatedOrderIsPaidOnceByRepeatedNotifications()
    {
        var user = await site.AddUser();
        var browser = await site.SignIn(user);
        var redirect = await browser.Post("/Payment/CreatePayment", new() { ["planId"] = "2" }, "/Account/Profile");
        Assert.StartsWith("https://sandbox.vnpayment.vn/", redirect.Headers.Location!.ToString());
        var order = await site.Db(db => db.VnPayOrders.AsNoTracking().SingleAsync(o => o.UserId == user.Id));
        // A later check with VNPay looks the order up by exactly this date.
        Assert.Contains("vnp_CreateDate=" + VnPaySettlement.FormatDate(order.CreatedAtUtc!.Value), redirect.Headers.Location.Query);

        var visitor = site.NewBrowser();
        Assert.Contains("\"97\"", await visitor.Client.GetStringAsync(Ipn(order, secret: "wrong")));
        Assert.Contains("\"04\"", await visitor.Client.GetStringAsync(Ipn(order, amount: 1)));
        Assert.Null((await site.Reload(user)).VipExpirationDate);

        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => visitor.Client.GetStringAsync(Ipn(order))));
        Assert.Single(replies, r => r.Contains("\"00\""));
        Assert.Equal(7, replies.Count(r => r.Contains("\"02\"")));
        AssertVip(await site.Reload(user), months: 3);
    }

    [SqlFact]
    public async Task AdministratorCanSettleAnOrderWhoseNotificationWasLost()
    {
        var user = await site.AddUser();
        var order = await AddOrder(user, DateTime.UtcNow.AddHours(-1));
        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));

        string? userAgent = null;
        site.VnPayReply = (request, body) =>
        {
            userAgent = request.Headers.UserAgent.ToString();
            var query = JsonDocument.Parse(body).RootElement;
            Assert.Equal("querydr", query.GetProperty("vnp_Command").GetString());
            Assert.Equal(VnPaySettlement.FormatDate(order.CreatedAtUtc!.Value), query.GetProperty("vnp_TransactionDate").GetString());
            return Reply(order, secret: "forged");
        };
        var check = await Check();
        Assert.False(string.IsNullOrWhiteSpace(userAgent), "Expected a User-Agent header on the VNPay query.");
        Assert.Contains("could not be verified", check);
        Assert.Null((await site.Reload(user)).VipExpirationDate);

        site.VnPayReply = (_, _) => Reply(order, status: "01");
        Assert.Contains("not finished", await Check());
        site.VnPayReply = (_, _) => Reply(order, status: "07");
        Assert.Contains("merchant portal", await Check());
        site.VnPayReply = (_, _) => Reply(order, amount: 100);
        Assert.Contains("Invalid amount", await Check());
        Assert.Null((await site.Reload(user)).VipExpirationDate);

        site.VnPayReply = (_, _) => Reply(order);
        Assert.Contains("VIP access was extended", await Check());
        AssertVip(await site.Reload(user), months: 1);
        Assert.Contains("already has a final result", await Check());
        Assert.Contains("\"02\"", await site.NewBrowser().Client.GetStringAsync(Ipn(order)));

        async Task<string> Check()
        {
            await admin.Post($"/Admin/Payments?handler=Check&reference={order.Reference}", [], "/Admin/Courses");
            return await admin.Client.GetStringAsync("/Admin/Payments");
        }
    }

    [SqlFact]
    public async Task AdministratorCanSeeUnsignedVnPayQueryErrorsWithoutSettlingTheOrder()
    {
        var user = await site.AddUser();
        var order = await AddOrder(user, DateTime.UtcNow.AddHours(-1));
        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));

        var result = await Check("""{"vnp_ResponseCode":"99","vnp_Message":"Unexpected error"}""");
        Assert.Contains("VNPay could not answer this check (code 99: Unexpected error). The order was not changed.", result);

        const string prefix = "Unexpected error ";
        var suffix = new string('x', 200 - prefix.Length);
        var message = prefix.Insert(10, "\r\n\u0007") + suffix + "discarded suffix";
        result = await Check(JsonSerializer.Serialize(new { vnp_ResponseCode = "99", vnp_Message = message }));
        Assert.Contains($"(code 99: {prefix}{suffix}). The order was not changed.", result);
        Assert.DoesNotContain("discarded suffix", result);

        var pending = await site.Db(db => db.VnPayOrders.AsNoTracking().SingleAsync(o => o.Reference == order.Reference));
        Assert.Null(pending.CompletedAtUtc);
        Assert.False(pending.Succeeded);
        Assert.Null((await site.Reload(user)).VipExpirationDate);

        async Task<string> Check(string reply)
        {
            site.VnPayReply = (_, _) => reply;
            await admin.Post($"/Admin/Payments?handler=Check&reference={order.Reference}", [], "/Admin/Courses");
            return await admin.Client.GetStringAsync("/Admin/Payments");
        }
    }

    [SqlFact]
    public async Task OpenOrdersAreNotCheckedWhileTheCustomerCanStillPay()
    {
        var order = await AddOrder(await site.AddUser(), DateTime.UtcNow);
        var admin = await site.SignIn(await site.AddUser(RoleEnum.Admin));
        await admin.Post($"/Admin/Payments?handler=Check&reference={order.Reference}", [], "/Admin/Courses");
        Assert.Contains("can still pay", await admin.Client.GetStringAsync("/Admin/Payments"));
    }

    private static void AssertVip(User user, int months)
    {
        var expected = VietnamTime.Now.AddMonths(months);
        Assert.InRange(user.VipExpirationDate!.Value, expected.AddMinutes(-2), expected.AddMinutes(1));
    }

    private Task<int> CourseId() => site.Db(db => db.Courses.Select(c => c.Id).FirstAsync());

    private async Task<VnPayOrder> AddOrder(User user, DateTime created)
    {
        var order = new VnPayOrder
        {
            Reference = Guid.NewGuid().ToString("N"),
            UserId = user.Id,
            MerchantCode = SiteFixture.Merchant,
            AmountInMinorUnits = 4_900_000,
            VipMonths = 1,
            CreatedAtUtc = created
        };
        await site.Db(async db => { db.VnPayOrders.Add(order); return await db.SaveChangesAsync(); });
        return order;
    }

    private static string TransactionNo(VnPayOrder order) => (Convert.ToInt64(order.Reference[..10], 16) + 1).ToString();

    private static string Ipn(VnPayOrder order, long? amount = null, string secret = SiteFixture.Secret)
    {
        var payment = new VnPayLibrary();
        payment.AddRequestData("vnp_Amount", (amount ?? order.AmountInMinorUnits).ToString());
        payment.AddRequestData("vnp_ResponseCode", "00");
        payment.AddRequestData("vnp_TmnCode", order.MerchantCode);
        payment.AddRequestData("vnp_TransactionNo", TransactionNo(order));
        payment.AddRequestData("vnp_TransactionStatus", "00");
        payment.AddRequestData("vnp_TxnRef", order.Reference);
        return payment.CreateRequestUrl("/Payment/Ipn", secret);
    }

    private static string Reply(VnPayOrder order, string status = "00", long? amount = null, string secret = SiteFixture.Secret)
    {
        var fields = new Dictionary<string, string>
        {
            ["vnp_ResponseId"] = "reply",
            ["vnp_Command"] = "querydr",
            ["vnp_ResponseCode"] = "00",
            ["vnp_Message"] = "QueryDR Success",
            ["vnp_TmnCode"] = order.MerchantCode,
            ["vnp_TxnRef"] = order.Reference,
            ["vnp_Amount"] = (amount ?? order.AmountInMinorUnits).ToString(),
            ["vnp_BankCode"] = "NCB",
            ["vnp_TransactionNo"] = TransactionNo(order),
            ["vnp_TransactionType"] = "01",
            ["vnp_TransactionStatus"] = status,
            ["vnp_OrderInfo"] = "Mua goi VIP"
        };
        fields["vnp_SecureHash"] = VnPaySettlement.SignReply(name => fields.GetValueOrDefault(name, ""), secret);
        return JsonSerializer.Serialize(fields);
    }
}
